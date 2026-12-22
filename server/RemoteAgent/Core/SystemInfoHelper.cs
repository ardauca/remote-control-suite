using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace RemoteAgent.Core;

public sealed record TailscaleInfo(bool IsConnected, string? IpAddress, string? DnsName, string? RemoteUrl);

public static class SystemInfoHelper
{
    private static readonly object TailscaleCacheLock = new();
    private static TailscaleInfo? _cachedTailscaleInfo;
    private static int _cachedTailscalePort;
    private static long _cachedTailscaleAtTick;
    private const long TailscaleCacheTtlMs = 60_000;
    public static string GetOsDescription()
    {
        return $"{RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})";
    }

    public static string GetMdnsHostLabel()
    {
        var raw = (Environment.MachineName ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(raw))
        {
            return "remote-pc";
        }

        var sb = new StringBuilder(raw.Length);
        bool lastWasDash = false;

        foreach (char c in raw)
        {
            if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
            {
                sb.Append(c);
                lastWasDash = false;
            }
            else if (!lastWasDash && sb.Length > 0)
            {
                sb.Append('-');
                lastWasDash = true;
            }
        }

        var label = sb.ToString().Trim('-');
        if (label.Length > 63)
        {
            label = label[..63].TrimEnd('-');
        }

        return string.IsNullOrEmpty(label) ? "remote-pc" : label;
    }

    public static string GetMdnsHostname()
    {
        return $"{GetMdnsHostLabel()}.local";
    }

    public static string GetPermanentUrl(int port)
    {
        return $"http://{GetMdnsHostname()}:{port}";
    }

    public static TailscaleInfo GetTailscaleInfo(int port = 52520)
    {
        lock (TailscaleCacheLock)
        {
            if (_cachedTailscaleInfo != null &&
                _cachedTailscalePort == port &&
                Environment.TickCount64 - _cachedTailscaleAtTick < TailscaleCacheTtlMs)
            {
                return _cachedTailscaleInfo;
            }
        }

        string? tsIp = FindTailscaleIpv4();
        string? dnsName = null;

        if (!string.IsNullOrEmpty(tsIp))
        {
            dnsName = QueryTailscaleDnsName();
        }

        TailscaleInfo info;
        if (string.IsNullOrEmpty(tsIp))
        {
            info = new TailscaleInfo(false, null, null, null);
        }
        else
        {
            var remoteUrl = !string.IsNullOrEmpty(dnsName)
                ? $"https://{dnsName}"
                : $"http://{tsIp}:{port}";
            info = new TailscaleInfo(true, tsIp, dnsName, remoteUrl);
        }

        lock (TailscaleCacheLock)
        {
            _cachedTailscaleInfo = info;
            _cachedTailscalePort = port;
            _cachedTailscaleAtTick = Environment.TickCount64;
        }

        return info;
    }

    private static string? FindTailscaleIpv4()
    {
        string? fallbackIp = null;
        try
        {
            foreach (var netInterface in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (netInterface.OperationalStatus != OperationalStatus.Up ||
                    netInterface.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                IPInterfaceProperties ipProps;
                try
                {
                    ipProps = netInterface.GetIPProperties();
                }
                catch
                {
                    continue;
                }

                bool looksLikeTailscale =
                    netInterface.Name.Contains("tailscale", StringComparison.OrdinalIgnoreCase) ||
                    netInterface.Description.Contains("tailscale", StringComparison.OrdinalIgnoreCase);

                foreach (var addr in ipProps.UnicastAddresses)
                {
                    if (addr.Address.AddressFamily != AddressFamily.InterNetwork)
                    {
                        continue;
                    }

                    var bytes = addr.Address.GetAddressBytes();
                    if (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127)
                    {
                        var ipStr = addr.Address.ToString();
                        if (looksLikeTailscale)
                        {
                            return ipStr;
                        }
                        fallbackIp ??= ipStr;
                    }
                }
            }
        }
        catch
        {
            // Ignore interface enumeration failures
        }

        return fallbackIp;
    }

    private static string? QueryTailscaleDnsName()
    {
        var candidates = new List<string> { "tailscale" };
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrEmpty(programFiles))
        {
            candidates.Add(Path.Combine(programFiles, "Tailscale", "tailscale.exe"));
        }

        foreach (var exe in candidates)
        {
            try
            {
                if (Path.IsPathRooted(exe) && !File.Exists(exe))
                {
                    continue;
                }

                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = "status --json",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8
                };

                using var process = Process.Start(psi);
                if (process == null) continue;

                var stdoutTask = process.StandardOutput.ReadToEndAsync();
                _ = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(1500))
                {
                    try { process.Kill(entireProcessTree: true); } catch { }
                    return null;
                }

                if (process.ExitCode != 0)
                {
                    return null;
                }

                var json = stdoutTask.Wait(250) ? stdoutTask.Result : string.Empty;
                if (string.IsNullOrWhiteSpace(json))
                {
                    return null;
                }

                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("Self", out var self) &&
                    self.TryGetProperty("DNSName", out var dnsProp) &&
                    dnsProp.ValueKind == JsonValueKind.String)
                {
                    var dns = dnsProp.GetString()?.Trim().TrimEnd('.');
                    return string.IsNullOrEmpty(dns) ? null : dns;
                }

                return null;
            }
            catch
            {
                // Try next candidate or treat DNS name as unavailable
            }
        }

        return null;
    }

    public static string? GetPrimaryMacAddress()
    {
        var candidates = new List<(string Mac, int Priority)>();
        try
        {
            foreach (var netInterface in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (netInterface.OperationalStatus != OperationalStatus.Up ||
                    netInterface.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                    netInterface.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                byte[] macBytes;
                try
                {
                    macBytes = netInterface.GetPhysicalAddress().GetAddressBytes();
                }
                catch
                {
                    continue;
                }

                if (macBytes.Length != 6 || macBytes.All(b => b == 0))
                {
                    continue;
                }

                bool hasIpv4Gateway = false;
                try
                {
                    hasIpv4Gateway = netInterface.GetIPProperties().GatewayAddresses.Any(g =>
                        g.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !IPAddress.Any.Equals(g.Address));
                }
                catch
                {
                    // Ignore property read failures
                }

                int typeScore = netInterface.NetworkInterfaceType switch
                {
                    NetworkInterfaceType.Ethernet => 0,
                    NetworkInterfaceType.GigabitEthernet => 0,
                    NetworkInterfaceType.Wireless80211 => 1,
                    _ => 5
                };

                var label = $"{netInterface.Name} {netInterface.Description}";
                bool looksVirtual =
                    label.Contains("virtual", StringComparison.OrdinalIgnoreCase) ||
                    label.Contains("hyper-v", StringComparison.OrdinalIgnoreCase) ||
                    label.Contains("wsl", StringComparison.OrdinalIgnoreCase) ||
                    label.Contains("vmware", StringComparison.OrdinalIgnoreCase) ||
                    label.Contains("vbox", StringComparison.OrdinalIgnoreCase) ||
                    label.Contains("tailscale", StringComparison.OrdinalIgnoreCase) ||
                    label.Contains("tap-", StringComparison.OrdinalIgnoreCase) ||
                    label.Contains("vpn", StringComparison.OrdinalIgnoreCase);

                int priority = (hasIpv4Gateway ? 0 : 10) + typeScore + (looksVirtual ? 2 : 0);
                var mac = string.Join(":", macBytes.Select(b => b.ToString("X2")));
                candidates.Add((mac, priority));
            }
        }
        catch
        {
            return null;
        }

        return candidates
            .OrderBy(c => c.Priority)
            .Select(c => c.Mac)
            .FirstOrDefault();
    }

    public static List<string> GetLocalIpAddresses()
    {
        var candidates = new List<(string Ip, int Priority)>();
        try
        {
            foreach (var netInterface in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (netInterface.OperationalStatus != OperationalStatus.Up ||
                    netInterface.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                    netInterface.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                IPInterfaceProperties ipProps;
                try
                {
                    ipProps = netInterface.GetIPProperties();
                }
                catch
                {
                    continue;
                }

                bool hasIpv4Gateway = ipProps.GatewayAddresses.Any(g =>
                    g.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !IPAddress.Any.Equals(g.Address));

                int typeScore = netInterface.NetworkInterfaceType switch
                {
                    NetworkInterfaceType.Ethernet => 0,
                    NetworkInterfaceType.GigabitEthernet => 0,
                    NetworkInterfaceType.Wireless80211 => 1,
                    _ => 5
                };

                int priority = (hasIpv4Gateway ? 0 : 10) + typeScore;

                foreach (var addr in ipProps.UnicastAddresses)
                {
                    if (addr.Address.AddressFamily != AddressFamily.InterNetwork)
                    {
                        continue;
                    }

                    var bytes = addr.Address.GetAddressBytes();
                    if (bytes[0] == 127 || (bytes[0] == 169 && bytes[1] == 254))
                    {
                        continue;
                    }

                    var ipStr = addr.Address.ToString();
                    if (!candidates.Any(c => c.Ip == ipStr))
                    {
                        candidates.Add((ipStr, priority));
                    }
                }
            }
        }
        catch
        {
            // Fallback below
        }

        var ips = candidates
            .OrderBy(c => c.Priority)
            .Select(c => c.Ip)
            .ToList();

        if (ips.Count == 0)
        {
            ips.Add("127.0.0.1");
        }

        return ips;
    }

    public static List<string> GetCapabilities()
    {
        return new List<string>
        {
            "system.status",
            "system.heartbeat",
            "mouse.control",
            "input.mouse",
            "keyboard.control",
            "input.keyboard",
            "media.control",
            "volume.control",
            "power.control"
        };
    }
}
