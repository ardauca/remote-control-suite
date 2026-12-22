using System.Collections.Concurrent;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using RemoteAgent.Network.Protocol;

namespace RemoteAgent.Platform.Telemetry;

public sealed class SystemTelemetryService : IDisposable
{
    private const int IntervalMs = 2000;
    private const long BrightnessCacheTtlMs = 15_000;
    private const uint MonitorDefaultToPrimary = 1;

    private readonly ILogger<SystemTelemetryService> _logger;
    private readonly ConcurrentDictionary<string, byte> _subscribers = new();
    private readonly object _timerLock = new();
    private readonly object _sampleLock = new();

    private System.Threading.Timer? _timer;
    private bool _disposed;

    // CPU baseline
    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private double _lastCpuPercent;

    // Net baseline
    private long _prevNetBytesRx;
    private long _prevNetBytesTx;
    private long _prevNetTick;
    private double _lastNetRxKbps;
    private double _lastNetTxKbps;

    // Cached GPU name & brightness
    private readonly string? _cachedGpuName;
    private int? _cachedBrightness;
    private bool _cachedBrightnessSupported;
    private long _brightnessCachedAtTick;

    public event Action<IReadOnlyCollection<string>, TelemetryStatePayload>? TelemetryUpdated;

    #region Win32 P/Invoke
    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint LowDateTime;
        public uint HighDateTime;
        public readonly ulong ToUInt64() => ((ulong)HighDateTime << 32) | LowDateTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointStruct
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PhysicalMonitor
    {
        public IntPtr hPhysicalMonitor;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szPhysicalMonitorDescription;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FileTime lpIdleTime, out FileTime lpKernelTime, out FileTime lpUserTime);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DisplayDevice lpDisplayDevice, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(PointStruct pt, uint dwFlags);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint pdwNumberOfPhysicalMonitors);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint dwPhysicalMonitorArraySize, [Out] PhysicalMonitor[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyPhysicalMonitors(uint dwPhysicalMonitorArraySize, [In] PhysicalMonitor[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorBrightness(IntPtr hMonitor, out uint pdwMinimumBrightness, out uint pdwCurrentBrightness, out uint pdwMaximumBrightness);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetMonitorBrightness(IntPtr hMonitor, uint dwNewBrightness);
    #endregion

    public SystemTelemetryService(ILogger<SystemTelemetryService> logger)
    {
        _logger = logger;
        _cachedGpuName = QueryPrimaryGpuName();
        PrimeBaselines();
    }

    public TelemetryStatePayload Subscribe(string connectionId)
    {
        if (!string.IsNullOrEmpty(connectionId))
        {
            _subscribers.TryAdd(connectionId, 1);
            EnsureTimerState();
        }
        return CollectSnapshot();
    }

    public void Unsubscribe(string connectionId)
    {
        if (!string.IsNullOrEmpty(connectionId))
        {
            _subscribers.TryRemove(connectionId, out _);
            EnsureTimerState();
        }
    }

    public void RemoveConnection(string connectionId) => Unsubscribe(connectionId);

    public TelemetryStatePayload GetSnapshot() => CollectSnapshot();

    public TelemetryStatePayload SetBrightness(int level)
    {
        int clamped = Math.Clamp(level, 0, 100);
        bool updated = TrySetDdcBrightness(clamped);

        lock (_sampleLock)
        {
            if (updated)
            {
                _cachedBrightness = clamped;
                _cachedBrightnessSupported = true;
                _brightnessCachedAtTick = Environment.TickCount64;
            }
            else
            {
                _brightnessCachedAtTick = 0; // Force refresh on next read
            }
        }

        return CollectSnapshot();
    }

    private void EnsureTimerState()
    {
        lock (_timerLock)
        {
            if (_disposed)
            {
                _timer?.Dispose();
                _timer = null;
                return;
            }

            if (!_subscribers.IsEmpty && _timer == null)
            {
                _timer = new System.Threading.Timer(OnTimerTick, null, IntervalMs, IntervalMs);
                _logger.LogDebug("Started telemetry polling timer (2s interval).");
            }
            else if (_subscribers.IsEmpty && _timer != null)
            {
                _timer.Dispose();
                _timer = null;
                _logger.LogDebug("Stopped telemetry polling timer (no subscribers).");
            }
        }
    }

    private void OnTimerTick(object? state)
    {
        if (_disposed || _subscribers.IsEmpty)
        {
            EnsureTimerState();
            return;
        }

        try
        {
            var targets = _subscribers.Keys.ToList();
            if (targets.Count == 0) return;

            var snapshot = CollectSnapshot();
            TelemetryUpdated?.Invoke(targets, snapshot);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Telemetry poll tick failed.");
        }
    }

    private void PrimeBaselines()
    {
        lock (_sampleLock)
        {
            if (GetSystemTimes(out var idle, out var kernel, out var user))
            {
                _prevIdle = idle.ToUInt64();
                _prevKernel = kernel.ToUInt64();
                _prevUser = user.ToUInt64();
            }

            var (rx, tx) = ReadTotalNetworkBytes();
            _prevNetBytesRx = rx;
            _prevNetBytesTx = tx;
            _prevNetTick = Environment.TickCount64;
        }
    }

    private TelemetryStatePayload CollectSnapshot()
    {
        double cpuPercent;
        double netRxKbps;
        double netTxKbps;
        int? brightness;
        bool brightnessSupported;

        lock (_sampleLock)
        {
            cpuPercent = SampleCpuPercent();
            (netRxKbps, netTxKbps) = SampleNetworkKbps();
            (brightness, brightnessSupported) = GetCachedBrightness();
        }

        var (ramUsedGb, ramTotalGb, ramPercent) = SampleMemory();
        var disks = SampleDisks();

        return new TelemetryStatePayload
        {
            CpuPercent = Math.Round(cpuPercent, 1),
            RamUsedGb = Math.Round(ramUsedGb, 2),
            RamTotalGb = Math.Round(ramTotalGb, 2),
            RamPercent = Math.Round(ramPercent, 1),
            Disks = disks,
            NetRxKbps = Math.Round(netRxKbps, 1),
            NetTxKbps = Math.Round(netTxKbps, 1),
            UptimeSeconds = Environment.TickCount64 / 1000,
            GpuName = _cachedGpuName,
            GpuPercent = null,
            Brightness = brightness,
            BrightnessSupported = brightnessSupported,
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };
    }

    private double SampleCpuPercent()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user))
        {
            return _lastCpuPercent;
        }

        ulong curIdle = idle.ToUInt64();
        ulong curKernel = kernel.ToUInt64();
        ulong curUser = user.ToUInt64();

        ulong idleDelta = curIdle >= _prevIdle ? curIdle - _prevIdle : 0;
        ulong kernelDelta = curKernel >= _prevKernel ? curKernel - _prevKernel : 0;
        ulong userDelta = curUser >= _prevUser ? curUser - _prevUser : 0;
        ulong totalDelta = kernelDelta + userDelta;

        if (totalDelta > 0)
        {
            _prevIdle = curIdle;
            _prevKernel = curKernel;
            _prevUser = curUser;
            double busy = totalDelta > idleDelta ? totalDelta - idleDelta : 0;
            _lastCpuPercent = Math.Clamp((busy * 100.0) / totalDelta, 0.0, 100.0);
        }

        return _lastCpuPercent;
    }

    private (double RxKbps, double TxKbps) SampleNetworkKbps()
    {
        long now = Environment.TickCount64;
        double elapsedSec = (now - _prevNetTick) / 1000.0;
        if (elapsedSec < 0.25)
        {
            return (_lastNetRxKbps, _lastNetTxKbps);
        }

        var (rx, tx) = ReadTotalNetworkBytes();
        long rxDelta = rx >= _prevNetBytesRx ? rx - _prevNetBytesRx : 0;
        long txDelta = tx >= _prevNetBytesTx ? tx - _prevNetBytesTx : 0;

        _prevNetBytesRx = rx;
        _prevNetBytesTx = tx;
        _prevNetTick = now;

        _lastNetRxKbps = Math.Max(0, (rxDelta / 1024.0) / elapsedSec);
        _lastNetTxKbps = Math.Max(0, (txDelta / 1024.0) / elapsedSec);
        return (_lastNetRxKbps, _lastNetTxKbps);
    }

    private static (long Rx, long Tx) ReadTotalNetworkBytes()
    {
        long rx = 0;
        long tx = 0;
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up ||
                    ni.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                    ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                try
                {
                    var stats = ni.GetIPv4Statistics();
                    rx += stats.BytesReceived;
                    tx += stats.BytesSent;
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
        return (rx, tx);
    }

    private static (double UsedGb, double TotalGb, double Percent) SampleMemory()
    {
        try
        {
            var status = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (GlobalMemoryStatusEx(ref status) && status.ullTotalPhys > 0)
            {
                const double bytesPerGb = 1024.0 * 1024.0 * 1024.0;
                double totalGb = status.ullTotalPhys / bytesPerGb;
                double usedGb = (status.ullTotalPhys - status.ullAvailPhys) / bytesPerGb;
                double percent = (usedGb / totalGb) * 100.0;
                return (usedGb, totalGb, Math.Clamp(percent, 0, 100));
            }
        }
        catch
        {
        }
        return (0, 0, 0);
    }

    private static List<DiskInfoItem> SampleDisks()
    {
        var list = new List<DiskInfoItem>();
        const double bytesPerGb = 1024.0 * 1024.0 * 1024.0;
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (!drive.IsReady || drive.DriveType != DriveType.Fixed) continue;
                    double totalGb = drive.TotalSize / bytesPerGb;
                    double freeGb = drive.AvailableFreeSpace / bytesPerGb;
                    double usedPercent = totalGb > 0 ? Math.Clamp(((totalGb - freeGb) / totalGb) * 100.0, 0, 100) : 0;

                    list.Add(new DiskInfoItem
                    {
                        Name = drive.Name.TrimEnd('\\'),
                        Label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? drive.Name.TrimEnd('\\') : drive.VolumeLabel,
                        TotalGb = Math.Round(totalGb, 1),
                        FreeGb = Math.Round(freeGb, 1),
                        UsedPercent = Math.Round(usedPercent, 1)
                    });
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
        return list;
    }

    private static string? QueryPrimaryGpuName()
    {
        try
        {
            var device = new DisplayDevice();
            device.cb = Marshal.SizeOf<DisplayDevice>();
            if (EnumDisplayDevices(null, 0, ref device, 0) && !string.IsNullOrWhiteSpace(device.DeviceString))
            {
                return device.DeviceString.Trim();
            }
        }
        catch
        {
        }
        return null;
    }

    private (int? Brightness, bool Supported) GetCachedBrightness()
    {
        long now = Environment.TickCount64;
        if (_brightnessCachedAtTick != 0 && now - _brightnessCachedAtTick < BrightnessCacheTtlMs)
        {
            return (_cachedBrightness, _cachedBrightnessSupported);
        }

        var (level, supported) = TryGetDdcBrightness();
        _cachedBrightness = level;
        _cachedBrightnessSupported = supported;
        _brightnessCachedAtTick = now;
        return (level, supported);
    }

    private static (int? Level, bool Supported) TryGetDdcBrightness()
    {
        try
        {
            var hMonitor = MonitorFromPoint(new PointStruct { X = 0, Y = 0 }, MonitorDefaultToPrimary);
            if (hMonitor == IntPtr.Zero) return (null, false);

            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) || count == 0)
            {
                return (null, false);
            }

            var monitors = new PhysicalMonitor[count];
            if (!GetPhysicalMonitorsFromHMONITOR(hMonitor, count, monitors))
            {
                return (null, false);
            }

            try
            {
                foreach (var pm in monitors)
                {
                    if (GetMonitorBrightness(pm.hPhysicalMonitor, out uint min, out uint current, out uint max) && max > min)
                    {
                        int pct = (int)Math.Round(((current - min) * 100.0) / (max - min));
                        return (Math.Clamp(pct, 0, 100), true);
                    }
                }
            }
            finally
            {
                DestroyPhysicalMonitors(count, monitors);
            }
        }
        catch
        {
        }
        return (null, false);
    }

    private static bool TrySetDdcBrightness(int percent)
    {
        try
        {
            var hMonitor = MonitorFromPoint(new PointStruct { X = 0, Y = 0 }, MonitorDefaultToPrimary);
            if (hMonitor == IntPtr.Zero) return false;

            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) || count == 0)
            {
                return false;
            }

            var monitors = new PhysicalMonitor[count];
            if (!GetPhysicalMonitorsFromHMONITOR(hMonitor, count, monitors))
            {
                return false;
            }

            bool anySuccess = false;
            try
            {
                foreach (var pm in monitors)
                {
                    if (GetMonitorBrightness(pm.hPhysicalMonitor, out uint min, out _, out uint max) && max > min)
                    {
                        uint target = min + (uint)Math.Round(((max - min) * percent) / 100.0);
                        if (SetMonitorBrightness(pm.hPhysicalMonitor, Math.Clamp(target, min, max)))
                        {
                            anySuccess = true;
                        }
                    }
                }
            }
            finally
            {
                DestroyPhysicalMonitors(count, monitors);
            }

            return anySuccess;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _subscribers.Clear();
        lock (_timerLock)
        {
            _timer?.Dispose();
            _timer = null;
        }
    }
}
