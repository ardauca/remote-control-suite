using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using Microsoft.Extensions.Logging;
using RemoteAgent.Network.Protocol;

namespace RemoteAgent.Platform.Screen;

public class ScreenStreamCoordinator : IDisposable
{
    private readonly ILogger<ScreenStreamCoordinator> _logger;
    private readonly IScreenCaptureEngine _captureEngine;
    private readonly ConcurrentDictionary<string, ClientStreamSession> _sessions = new();
    private readonly object _loopLock = new();

    private CancellationTokenSource? _captureCts;
    private Task? _captureTask;
    private System.Threading.Timer? _telemetryTimer;
    private uint _sequenceCounter = 0;

    public event Action<string, ScreenTelemetryPayload>? TelemetryUpdated;

    public ScreenStreamCoordinator(ILogger<ScreenStreamCoordinator> logger, IScreenCaptureEngine captureEngine)
    {
        _logger = logger;
        _captureEngine = captureEngine;
    }

    public void StartStream(string connectionId, Func<byte[], CancellationToken, Task<bool>> sendFrame, ScreenStartPayload config)
    {
        lock (_loopLock)
        {
            // If session already exists, update config
            if (_sessions.TryGetValue(connectionId, out var existing))
            {
                existing.UpdateConfig(config);
                _logger.LogInformation("Updated screen stream config for {ConnectionId}: FPS={Fps}, Q={Q}, Scale={Scale}", 
                    connectionId, config.Fps, config.Quality, config.Scale);
                return;
            }

            var session = new ClientStreamSession(connectionId, sendFrame, config);
            _sessions[connectionId] = session;

            _logger.LogInformation("Started screen stream for {ConnectionId}: FPS={Fps}, Q={Q}, Scale={Scale}, Monitor={Monitor}", 
                connectionId, config.Fps, config.Quality, config.Scale, config.MonitorIndex);

            // Start sender task for this client
            session.SenderTask = Task.Run(() => ClientSenderLoopAsync(session, session.Cts.Token));

            // Ensure master capture loop is running
            EnsureCaptureLoopRunning();
        }
    }

    public void StopStream(string connectionId)
    {
        lock (_loopLock)
        {
            if (_sessions.TryRemove(connectionId, out var session))
            {
                session.Dispose();
                _logger.LogInformation("Stopped screen stream for {ConnectionId}", connectionId);
            }

            if (_sessions.IsEmpty)
            {
                StopCaptureLoop();
            }
        }
    }

    public CapturedFrame? CaptureSnapshot(int monitorIndex = 0, float scale = 1.0f, int quality = 85)
    {
        return _captureEngine.CaptureFrame(monitorIndex, scale, quality, unchecked(++_sequenceCounter));
    }

    public List<ScreenMonitorInfo> GetMonitors() => _captureEngine.GetMonitors();

    private void EnsureCaptureLoopRunning()
    {
        if (_captureTask == null || _captureTask.IsCompleted)
        {
            _captureCts = new CancellationTokenSource();
            _captureTask = Task.Run(() => MasterCaptureLoopAsync(_captureCts.Token));
            _telemetryTimer = new System.Threading.Timer(OnTelemetryTick, null, 1000, 1000);
            _logger.LogInformation("Master screen capture loop started.");
        }
    }

    private void StopCaptureLoop()
    {
        try
        {
            _telemetryTimer?.Dispose();
            _telemetryTimer = null;

            if (_captureCts != null)
            {
                _captureCts.Cancel();
                _captureCts.Dispose();
                _captureCts = null;
            }
            _captureTask = null;
            _logger.LogInformation("Master screen capture loop stopped (zero idle overhead).");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error stopping master capture loop");
        }
    }

    private async Task MasterCaptureLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && !_sessions.IsEmpty)
        {
            try
            {
                // Find highest target FPS among active sessions to drive capture rate
                int targetFps = 10;
                foreach (var s in _sessions.Values)
                {
                    if (s.Config.Fps > targetFps) targetFps = s.Config.Fps;
                }
                targetFps = Math.Clamp(targetFps, 1, 30);
                int frameIntervalMs = 1000 / targetFps;

                var loopStart = Stopwatch.StartNew();

                // Capture each unique effective configuration needed so ABR adapts encoding cost cleanly
                var groups = _sessions.Values
                    .GroupBy(s => (s.Config.MonitorIndex, s.EffectiveScale, s.EffectiveQuality))
                    .ToList();

                long nowTick = Environment.TickCount64;
                foreach (var group in groups)
                {
                    var (monIdx, effScale, effQuality) = group.Key;
                    var seq = unchecked(++_sequenceCounter);

                    var frame = _captureEngine.CaptureFrame(monIdx, effScale, effQuality, seq);
                    if (frame == null) continue;

                    byte[]? packedPacket = null;

                    foreach (var session in group)
                    {
                        if (!session.ShouldSendFrame(frame, nowTick))
                        {
                            continue;
                        }

                        packedPacket ??= BinaryFrameHeader.Pack(frame);
                        session.PostLatestFrame(packedPacket, frame, nowTick);
                    }
                }

                loopStart.Stop();
                int elapsed = (int)loopStart.ElapsedMilliseconds;
                int delay = Math.Max(1, frameIntervalMs - elapsed);

                await Task.Delay(delay, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Exception in master capture loop");
                await Task.Delay(50, ct);
            }
        }
    }

    private async Task ClientSenderLoopAsync(ClientStreamSession session, CancellationToken ct)
    {
        var sendSw = new Stopwatch();
        int consecutiveFailures = 0;

        while (!ct.IsCancellationRequested && !session.Cts.IsCancellationRequested)
        {
            try
            {
                await session.Signal.WaitAsync(ct);

                // Atomic pop: Grab the newest frame slot
                var packet = Interlocked.Exchange(ref session.LatestUnsentPacket, null);
                if (packet == null) continue;

                sendSw.Restart();
                bool sent = await session.SendFrameAsync(packet, ct);
                sendSw.Stop();

                if (!sent)
                {
                    consecutiveFailures++;
                    session.RecordDropped();

                    // Only terminate after prolonged, continuous failure (e.g. 100 consecutive dropped frames ~10-15s)
                    if (consecutiveFailures >= 100)
                    {
                        _logger.LogWarning("Sender loop terminating for {ConnectionId}: 100 consecutive send failures.", session.ConnectionId);
                        break;
                    }

                    // Transient backoff to give network socket buffer time to drain
                    await Task.Delay(30, ct);
                    continue;
                }

                consecutiveFailures = 0;
                session.RecordSent(packet.Length, sendSw.ElapsedMilliseconds);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Sender loop terminating for {ConnectionId}: {Msg}", session.ConnectionId, ex.Message);
                break;
            }
        }

        StopStream(session.ConnectionId);
    }

    private void OnTelemetryTick(object? state)
    {
        var engineName = _captureEngine.EngineName;
        foreach (var session in _sessions.Values)
        {
            var telemetry = session.ComputeTelemetry(engineName);
            TelemetryUpdated?.Invoke(session.ConnectionId, telemetry);
        }
    }

    public void Dispose()
    {
        StopCaptureLoop();
        foreach (var s in _sessions.Values)
        {
            s.Dispose();
        }
        _sessions.Clear();
        _captureEngine.Dispose();
    }
}

public class ClientStreamSession : IDisposable
{
    private const long IdleKeepaliveIntervalMs = 2000;
    private const float MinAdaptiveScale = 0.4f;
    private const int MinAdaptiveQuality = 35;

    public string ConnectionId { get; }
    public Func<byte[], CancellationToken, Task<bool>> SendFrameAsync { get; }
    public ScreenStartPayload Config { get; private set; }
    public float EffectiveScale { get; private set; }
    public int EffectiveQuality { get; private set; }
    public CancellationTokenSource Cts { get; } = new();
    public SemaphoreSlim Signal { get; } = new(0, 1);
    public Task? SenderTask { get; set; }

    public byte[]? LatestUnsentPacket;

    // Idle skip / cursor-change state
    private long _lastSentTick;
    private bool _hasSentFrame;
    private ushort _lastCursorX;
    private ushort _lastCursorY;
    private byte _lastCursorShape;
    private bool _lastCursorVisible;

    // ABR + Telemetry Tracking
    private int _healthyTicks;
    private int _framesSentInterval;
    private int _framesDroppedInterval;
    private long _bytesSentInterval;
    private long _lastCaptureDurationMs;
    private long _lastEncodeDurationMs;
    private long _lastSendDurationMs;

    public ClientStreamSession(string connectionId, Func<byte[], CancellationToken, Task<bool>> sendFrame, ScreenStartPayload config)
    {
        ConnectionId = connectionId;
        SendFrameAsync = sendFrame;
        Config = config;
        EffectiveScale = Math.Clamp(config.Scale, 0.25f, 1.0f);
        EffectiveQuality = Math.Clamp(config.Quality, 10, 100);
    }

    public void UpdateConfig(ScreenStartPayload newConfig)
    {
        Config = newConfig;
        EffectiveScale = Math.Clamp(newConfig.Scale, 0.25f, 1.0f);
        EffectiveQuality = Math.Clamp(newConfig.Quality, 10, 100);
        _healthyTicks = 0;
        _hasSentFrame = false;
        _lastSentTick = 0;
    }

    public bool ShouldSendFrame(CapturedFrame frame, long nowTick)
    {
        if (!_hasSentFrame || !frame.Unchanged)
        {
            return true;
        }

        bool cursorChanged =
            frame.NormalizedCursorX != _lastCursorX ||
            frame.NormalizedCursorY != _lastCursorY ||
            frame.CursorShape != _lastCursorShape ||
            frame.CursorVisible != _lastCursorVisible;
        if (cursorChanged)
        {
            return true;
        }

        return (nowTick - _lastSentTick) >= IdleKeepaliveIntervalMs;
    }

    public void PostLatestFrame(byte[] packet, CapturedFrame frame, long nowTick)
    {
        _lastCaptureDurationMs = frame.CaptureDurationMs;
        _lastEncodeDurationMs = frame.EncodeDurationMs;
        _lastSentTick = nowTick;
        _hasSentFrame = true;
        _lastCursorX = frame.NormalizedCursorX;
        _lastCursorY = frame.NormalizedCursorY;
        _lastCursorShape = frame.CursorShape;
        _lastCursorVisible = frame.CursorVisible;

        // Latest frame swap: Drop any previously unconsumed frame
        var old = Interlocked.Exchange(ref LatestUnsentPacket, packet);
        if (old != null)
        {
            Interlocked.Increment(ref _framesDroppedInterval);
        }

        // Release signal if not already signaled
        if (Signal.CurrentCount == 0)
        {
            try
            {
                Signal.Release();
            }
            catch (SemaphoreFullException) { }
        }
    }

    public void RecordSent(int bytes, long sendDurationMs)
    {
        Interlocked.Increment(ref _framesSentInterval);
        Interlocked.Add(ref _bytesSentInterval, bytes);
        _lastSendDurationMs = sendDurationMs;
    }

    public void RecordDropped()
    {
        Interlocked.Increment(ref _framesDroppedInterval);
    }

    public ScreenTelemetryPayload ComputeTelemetry(string engineName)
    {
        int fps = Interlocked.Exchange(ref _framesSentInterval, 0);
        int dropped = Interlocked.Exchange(ref _framesDroppedInterval, 0);
        long bytesSec = Interlocked.Exchange(ref _bytesSentInterval, 0);
        long sendMs = _lastSendDurationMs;

        // Lightweight adaptive bitrate (ABR)
        float targetScale = Math.Clamp(Config.Scale, 0.25f, 1.0f);
        int targetQuality = Math.Clamp(Config.Quality, 10, 100);
        float minScale = Math.Min(MinAdaptiveScale, targetScale);
        int minQuality = Math.Min(MinAdaptiveQuality, targetQuality);

        if (sendMs > 120 || dropped > 2)
        {
            _healthyTicks = 0;
            EffectiveQuality = Math.Max(minQuality, EffectiveQuality - 10);
            if (EffectiveQuality <= minQuality || sendMs > 200)
            {
                EffectiveScale = Math.Max(minScale, (float)Math.Round(EffectiveScale - 0.1f, 2));
            }
        }
        else if (fps > 0 && sendMs < 40 && dropped == 0)
        {
            _healthyTicks++;
            if (_healthyTicks >= 3)
            {
                _healthyTicks = 0;
                if (EffectiveQuality < targetQuality)
                {
                    EffectiveQuality = Math.Min(targetQuality, EffectiveQuality + 5);
                }
                else if (EffectiveScale < targetScale)
                {
                    EffectiveScale = Math.Min(targetScale, (float)Math.Round(EffectiveScale + 0.05f, 2));
                }
            }
        }
        else
        {
            _healthyTicks = 0;
        }

        double mbMin = (bytesSec * 60.0) / (1024.0 * 1024.0);
        double gbHour = (mbMin * 60.0) / 1024.0;

        return new ScreenTelemetryPayload
        {
            ActualFps = fps,
            DroppedFrames = dropped,
            BytesPerSecond = bytesSec,
            EstimatedMbPerMinute = Math.Round(mbMin, 2),
            EstimatedGbPerHour = Math.Round(gbHour, 3),
            QueueDepth = LatestUnsentPacket != null ? 1 : 0,
            CaptureDurationMs = _lastCaptureDurationMs,
            EncodeDurationMs = _lastEncodeDurationMs,
            SendDurationMs = sendMs,
            Engine = engineName,
            EffectiveScale = EffectiveScale,
            EffectiveQuality = EffectiveQuality,
            MonitorIndex = Config.MonitorIndex
        };
    }

    private bool _disposed = false;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { Cts.Cancel(); } catch { }
        try { Signal.Dispose(); } catch { }
        try { Cts.Dispose(); } catch { }
    }
}
