using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace RemoteAgent.Platform.Screen;

/// <summary>
/// GPU-accelerated DXGI Desktop Duplication capture engine with seamless GDI fallback
/// for locked desktop, UAC, RDP, headless, or unsupported adapter environments.
/// </summary>
public sealed class DxgiScreenCaptureEngine : IScreenCaptureEngine
{
    private const long RetryBackoffMs = 3000;
    private static readonly ImageCodecInfo? JpegEncoder = ImageCodecInfo.GetImageDecoders()
        .FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);

    private readonly ILogger<DxgiScreenCaptureEngine> _logger;
    private readonly GdiScreenCaptureEngine _gdiFallback;
    private readonly object _captureLock = new();

    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private IDXGIOutputDuplication? _duplication;
    private ID3D11Texture2D? _stagingTexture;
    private int _activeMonitorIndex = -1;
    private int _activeWidth;
    private int _activeHeight;
    private Rectangle _activeBounds;

    private bool _inFallback;
    private long _retryAfterTick;
    private byte[]? _rowBuffer;
    private byte[]? _cachedJpeg;
    private float _cachedScale;
    private int _cachedQuality;
    private int _cachedWidth;
    private int _cachedHeight;
    private ulong _lastContentHash;
    private bool _hasContentHash;

    public string EngineName
    {
        get
        {
            lock (_captureLock)
            {
                return (!_inFallback && _duplication != null) ? "DXGI" : "GDI";
            }
        }
    }

    public DxgiScreenCaptureEngine(
        ILogger<DxgiScreenCaptureEngine> logger,
        ILogger<GdiScreenCaptureEngine> gdiLogger)
    {
        _logger = logger;
        _gdiFallback = new GdiScreenCaptureEngine(gdiLogger);
    }

    public List<ScreenMonitorInfo> GetMonitors() => _gdiFallback.GetMonitors();

    public CapturedFrame? CaptureFrame(int monitorIndex, float scale, int jpegQuality, uint sequenceNumber)
    {
        scale = Math.Clamp(scale, 0.25f, 1.0f);
        jpegQuality = Math.Clamp(jpegQuality, 10, 100);

        lock (_captureLock)
        {
            var screens = System.Windows.Forms.Screen.AllScreens;
            if (screens.Length == 0) return null;

            int resolvedIndex = (monitorIndex >= 0 && monitorIndex < screens.Length)
                ? monitorIndex
                : 0;
            var targetScreen = screens[resolvedIndex];

            long nowTick = Environment.TickCount64;
            if (_inFallback && nowTick < _retryAfterTick)
            {
                return _gdiFallback.CaptureFrame(resolvedIndex, scale, jpegQuality, sequenceNumber);
            }

            // Initialize or re-target DXGI duplication session if needed
            if (_duplication == null ||
                _activeMonitorIndex != resolvedIndex ||
                _activeBounds != targetScreen.Bounds)
            {
                if (!TryInitializeDxgi(resolvedIndex, targetScreen))
                {
                    EnterFallback();
                    return _gdiFallback.CaptureFrame(resolvedIndex, scale, jpegQuality, sequenceNumber);
                }
            }

            return CaptureWithDxgi(resolvedIndex, targetScreen, scale, jpegQuality, sequenceNumber);
        }
    }

    private CapturedFrame? CaptureWithDxgi(
        int monitorIndex,
        System.Windows.Forms.Screen targetScreen,
        float scale,
        int jpegQuality,
        uint sequenceNumber)
    {
        var sw = Stopwatch.StartNew();
        IDXGIResource? desktopResource = null;
        bool frameAcquired = false;

        try
        {
            var result = _duplication!.AcquireNextFrame(50, out var frameInfo, out desktopResource);
            if (result == Vortice.DXGI.ResultCode.WaitTimeout)
            {
                sw.Stop();
                if (HasMatchingCache(scale, jpegQuality))
                {
                    var (nx, ny, vis, shape) = CursorShapeHelper.GetCursorState(
                        _activeBounds.X, _activeBounds.Y, _activeWidth, _activeHeight);
                    return new CapturedFrame
                    {
                        SequenceNumber = sequenceNumber,
                        Data = _cachedJpeg!,
                        DataLength = _cachedJpeg!.Length,
                        DesktopWidth = _activeWidth,
                        DesktopHeight = _activeHeight,
                        NormalizedCursorX = nx,
                        NormalizedCursorY = ny,
                        CursorVisible = vis,
                        CursorShape = shape,
                        Unchanged = true,
                        CaptureDurationMs = sw.ElapsedMilliseconds,
                        EncodeDurationMs = 0,
                        TimestampUtc = DateTime.UtcNow
                    };
                }

                // First frame timeout before desktop painted: return GDI frame while keeping DXGI session ready
                return _gdiFallback.CaptureFrame(monitorIndex, scale, jpegQuality, sequenceNumber);
            }

            if (result.Failure || desktopResource == null)
            {
                _logger.LogDebug("DXGI AcquireNextFrame failed (HRESULT 0x{Code:X8}); switching to GDI fallback.", result.Code);
                EnterFallback();
                return _gdiFallback.CaptureFrame(monitorIndex, scale, jpegQuality, sequenceNumber);
            }

            frameAcquired = true;

            var (normX, normY, cursorVisible, cursorShape) = CursorShapeHelper.GetCursorState(
                _activeBounds.X, _activeBounds.Y, _activeWidth, _activeHeight);

            bool dxgiNoPixelDelta = frameInfo.AccumulatedFrames == 0 && frameInfo.TotalMetadataBufferSize == 0;
            if (dxgiNoPixelDelta && HasMatchingCache(scale, jpegQuality))
            {
                sw.Stop();
                return new CapturedFrame
                {
                    SequenceNumber = sequenceNumber,
                    Data = _cachedJpeg!,
                    DataLength = _cachedJpeg!.Length,
                    DesktopWidth = _activeWidth,
                    DesktopHeight = _activeHeight,
                    NormalizedCursorX = normX,
                    NormalizedCursorY = normY,
                    CursorVisible = cursorVisible,
                    CursorShape = cursorShape,
                    Unchanged = true,
                    CaptureDurationMs = sw.ElapsedMilliseconds,
                    EncodeDurationMs = 0,
                    TimestampUtc = DateTime.UtcNow
                };
            }

            using var frameTex = desktopResource.QueryInterface<ID3D11Texture2D>();
            _context!.CopyResource(_stagingTexture!, frameTex);

            var mapped = _context.Map(_stagingTexture!, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            try
            {
                int rowBytes = _activeWidth * 4;
                if (_rowBuffer == null || _rowBuffer.Length != rowBytes)
                {
                    _rowBuffer = new byte[rowBytes];
                }

                // Fast sampled content hash to detect no-op frame updates
                ulong hash = ComputeSampledHash(mapped.DataPointer, mapped.RowPitch, _activeWidth, _activeHeight, _rowBuffer);
                if (_hasContentHash && hash == _lastContentHash && HasMatchingCache(scale, jpegQuality))
                {
                    sw.Stop();
                    return new CapturedFrame
                    {
                        SequenceNumber = sequenceNumber,
                        Data = _cachedJpeg!,
                        DataLength = _cachedJpeg!.Length,
                        DesktopWidth = _activeWidth,
                        DesktopHeight = _activeHeight,
                        NormalizedCursorX = normX,
                        NormalizedCursorY = normY,
                        CursorVisible = cursorVisible,
                        CursorShape = cursorShape,
                        Unchanged = true,
                        CaptureDurationMs = sw.ElapsedMilliseconds,
                        EncodeDurationMs = 0,
                        TimestampUtc = DateTime.UtcNow
                    };
                }

                using var rawBmp = new Bitmap(_activeWidth, _activeHeight, PixelFormat.Format32bppRgb);
                var rect = new Rectangle(0, 0, _activeWidth, _activeHeight);
                var bmpData = rawBmp.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                try
                {
                    IntPtr src = mapped.DataPointer;
                    IntPtr dst = bmpData.Scan0;
                    int srcPitch = (int)mapped.RowPitch;
                    int dstPitch = bmpData.Stride;

                    for (int y = 0; y < _activeHeight; y++)
                    {
                        Marshal.Copy(src, _rowBuffer, 0, rowBytes);
                        Marshal.Copy(_rowBuffer, 0, dst, rowBytes);
                        src = IntPtr.Add(src, srcPitch);
                        dst = IntPtr.Add(dst, dstPitch);
                    }
                }
                finally
                {
                    rawBmp.UnlockBits(bmpData);
                }

                sw.Stop();
                long captureDuration = sw.ElapsedMilliseconds;

                var encodeSw = Stopwatch.StartNew();
                var jpegBytes = EncodeBitmapToJpeg(rawBmp, scale, jpegQuality);
                encodeSw.Stop();

                _cachedJpeg = jpegBytes;
                _cachedScale = scale;
                _cachedQuality = jpegQuality;
                _cachedWidth = _activeWidth;
                _cachedHeight = _activeHeight;
                _lastContentHash = hash;
                _hasContentHash = true;

                return new CapturedFrame
                {
                    SequenceNumber = sequenceNumber,
                    Data = jpegBytes,
                    DataLength = jpegBytes.Length,
                    DesktopWidth = _activeWidth,
                    DesktopHeight = _activeHeight,
                    NormalizedCursorX = normX,
                    NormalizedCursorY = normY,
                    CursorVisible = cursorVisible,
                    CursorShape = cursorShape,
                    Unchanged = false,
                    CaptureDurationMs = captureDuration,
                    EncodeDurationMs = encodeSw.ElapsedMilliseconds,
                    TimestampUtc = DateTime.UtcNow
                };
            }
            finally
            {
                _context.Unmap(_stagingTexture!, 0);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "DXGI capture error on monitor {MonitorIndex}; switching to GDI fallback.", monitorIndex);
            EnterFallback();
            return _gdiFallback.CaptureFrame(monitorIndex, scale, jpegQuality, sequenceNumber);
        }
        finally
        {
            desktopResource?.Dispose();
            if (frameAcquired && _duplication != null)
            {
                try { _duplication.ReleaseFrame(); } catch { }
            }
        }
    }

    private bool TryInitializeDxgi(int monitorIndex, System.Windows.Forms.Screen targetScreen)
    {
        ReleaseDxgiResources();

        IDXGIFactory1? factory = null;
        try
        {
            factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();

            for (uint adapterIdx = 0; factory.EnumAdapters1(adapterIdx, out var adapter).Success; adapterIdx++)
            {
                using (adapter)
                {
                    for (uint outputIdx = 0; adapter.EnumOutputs(outputIdx, out var output).Success; outputIdx++)
                    {
                        using (output)
                        {
                            var desc = output.Description;
                            bool matchByName = string.Equals(desc.DeviceName, targetScreen.DeviceName, StringComparison.OrdinalIgnoreCase);
                            var coords = desc.DesktopCoordinates;
                            int w = coords.Right - coords.Left;
                            int h = coords.Bottom - coords.Top;
                            bool matchByBounds =
                                coords.Left == targetScreen.Bounds.X &&
                                coords.Top == targetScreen.Bounds.Y &&
                                w == targetScreen.Bounds.Width &&
                                h == targetScreen.Bounds.Height;

                            if (!matchByName && !matchByBounds)
                            {
                                continue;
                            }

                            if (w <= 0 || h <= 0)
                            {
                                continue;
                            }

                            var levels = new[]
                            {
                                FeatureLevel.Level_11_0,
                                FeatureLevel.Level_10_1,
                                FeatureLevel.Level_10_0
                            };

                            var devResult = D3D11.D3D11CreateDevice(
                                adapter,
                                DriverType.Unknown,
                                DeviceCreationFlags.BgraSupport,
                                levels,
                                out ID3D11Device device,
                                out ID3D11DeviceContext context);

                            if (devResult.Failure || device == null || context == null)
                            {
                                device?.Dispose();
                                context?.Dispose();
                                return false;
                            }

                            using var output1 = output.QueryInterface<IDXGIOutput1>();
                            var duplication = output1.DuplicateOutput(device);

                            var stagingDesc = new Texture2DDescription
                            {
                                Width = (uint)w,
                                Height = (uint)h,
                                MipLevels = 1,
                                ArraySize = 1,
                                Format = Format.B8G8R8A8_UNorm,
                                SampleDescription = new SampleDescription(1, 0),
                                Usage = ResourceUsage.Staging,
                                BindFlags = BindFlags.None,
                                CPUAccessFlags = CpuAccessFlags.Read,
                                MiscFlags = ResourceOptionFlags.None
                            };

                            var staging = device.CreateTexture2D(stagingDesc);

                            _device = device;
                            _context = context;
                            _duplication = duplication;
                            _stagingTexture = staging;
                            _activeMonitorIndex = monitorIndex;
                            _activeWidth = w;
                            _activeHeight = h;
                            _activeBounds = targetScreen.Bounds;
                            _inFallback = false;
                            _cachedJpeg = null;
                            _hasContentHash = false;

                            _logger.LogInformation("DXGI Output Duplication initialized for monitor {Index} ({DeviceName}, {Width}x{Height}).",
                                monitorIndex, desc.DeviceName, w, h);
                            return true;
                        }
                    }
                }
            }

            _logger.LogWarning("DXGI output matching monitor {Index} ({DeviceName}) was not found; using GDI fallback.",
                monitorIndex, targetScreen.DeviceName);
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("DXGI initialization unavailable ({Message}); using GDI fallback.", ex.Message);
            ReleaseDxgiResources();
            return false;
        }
        finally
        {
            factory?.Dispose();
        }
    }

    private void EnterFallback()
    {
        ReleaseDxgiResources();
        _inFallback = true;
        _retryAfterTick = Environment.TickCount64 + RetryBackoffMs;
    }

    private void ReleaseDxgiResources()
    {
        try { _stagingTexture?.Dispose(); } catch { }
        try { _duplication?.Dispose(); } catch { }
        try { _context?.Dispose(); } catch { }
        try { _device?.Dispose(); } catch { }

        _stagingTexture = null;
        _duplication = null;
        _context = null;
        _device = null;
        _activeMonitorIndex = -1;
        _cachedJpeg = null;
        _hasContentHash = false;
    }

    private bool HasMatchingCache(float scale, int jpegQuality) =>
        _cachedJpeg != null &&
        _cachedWidth == _activeWidth &&
        _cachedHeight == _activeHeight &&
        Math.Abs(_cachedScale - scale) < 0.005f &&
        _cachedQuality == jpegQuality;

    private static ulong ComputeSampledHash(IntPtr dataPtr, uint rowPitch, int width, int height, byte[] rowBuffer)
    {
        const ulong fnvOffset = 14695981039346656037UL;
        const ulong fnvPrime = 1099511628211UL;
        ulong hash = fnvOffset;

        int rows = Math.Min(16, height);
        int cols = Math.Min(16, width);
        int rowStep = Math.Max(1, height / rows);
        int colStepBytes = Math.Max(4, (width / cols) * 4);
        int maxCopy = Math.Min(rowBuffer.Length, width * 4);

        for (int y = 0; y < height; y += rowStep)
        {
            IntPtr rowPtr = IntPtr.Add(dataPtr, (int)(y * rowPitch));
            Marshal.Copy(rowPtr, rowBuffer, 0, maxCopy);
            for (int x = 0; x + 3 < maxCopy; x += colStepBytes)
            {
                hash ^= rowBuffer[x];
                hash *= fnvPrime;
                hash ^= rowBuffer[x + 1];
                hash *= fnvPrime;
                hash ^= rowBuffer[x + 2];
                hash *= fnvPrime;
            }
        }

        return hash;
    }

    private static byte[] EncodeBitmapToJpeg(Bitmap rawBmp, float scale, int jpegQuality)
    {
        Bitmap target = rawBmp;
        Bitmap? scaled = null;

        try
        {
            if (scale < 0.98f)
            {
                int targetW = (int)(rawBmp.Width * scale) & ~1;
                int targetH = (int)(rawBmp.Height * scale) & ~1;
                if (targetW > 0 && targetH > 0)
                {
                    scaled = new Bitmap(targetW, targetH, PixelFormat.Format32bppRgb);
                    using var sg = Graphics.FromImage(scaled);
                    sg.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
                    sg.CompositingQuality = CompositingQuality.HighSpeed;
                    sg.SmoothingMode = SmoothingMode.HighSpeed;
                    sg.DrawImage(rawBmp, 0, 0, targetW, targetH);
                    target = scaled;
                }
            }

            using var ms = new MemoryStream();
            if (JpegEncoder != null)
            {
                using var encoderParams = new EncoderParameters(1);
                using var qualityParam = new EncoderParameter(Encoder.Quality, (long)jpegQuality);
                encoderParams.Param[0] = qualityParam;
                target.Save(ms, JpegEncoder, encoderParams);
            }
            else
            {
                target.Save(ms, ImageFormat.Jpeg);
            }
            return ms.ToArray();
        }
        finally
        {
            scaled?.Dispose();
        }
    }

    public void Dispose()
    {
        lock (_captureLock)
        {
            ReleaseDxgiResources();
            _gdiFallback.Dispose();
        }
    }
}
