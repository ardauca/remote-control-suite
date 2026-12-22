using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace RemoteAgent.Platform.Audio;

#pragma warning disable CS0618 // NAudio 3.1 marks WasapiLoopbackCapture/WasapiOut obsolete while retaining full API support.
/// <summary>
/// Provides driverless PC loopback audio capture (48kHz mono 16-bit PCM frames),
/// a WebSocket binary fallback stream ("AUD0" header + 24kHz mono PCM),
/// and optional iPhone-to-PC microphone injection into a VB-Cable virtual render device.
/// </summary>
public sealed class AudioStreamService : IDisposable
{
    public const int LoopbackSampleRate = 48000;
    public const int LoopbackFrameSamples = 960; // 20ms mono @ 48kHz
    public const int WsAudioSampleRate = 24000;  // 24kHz mono (2:1 decimation of 48kHz)
    public const int WsAudioHeaderSize = 8;      // "AUD0" (4) + uint32 LE sampleRate (4)

    private static readonly byte[] WsAudioMagic = [(byte)'A', (byte)'U', (byte)'D', (byte)'0'];
    private static readonly Guid MediaSubtypePcm = new("00000001-0000-0010-8000-00aa00389b71");
    private static readonly Guid MediaSubtypeIeeeFloat = new("00000003-0000-0010-8000-00aa00389b71");

    private static readonly string[] VirtualMicPatterns =
    [
        "CABLE Input",
        "VB-Audio",
        "Virtual Cable"
    ];

    private readonly ILogger<AudioStreamService> _logger;
    private readonly MMDeviceEnumerator _deviceEnumerator = new();
    private readonly object _loopbackLock = new();
    private readonly object _micLock = new();
    private readonly HashSet<string> _loopbackSubscribers = new(StringComparer.Ordinal);
    private readonly HashSet<string> _micSubscribers = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, WsAudioSink> _wsSinks = new(StringComparer.Ordinal);

    private WasapiLoopbackCapture? _loopbackCapture;
    private bool _loopbackRestartScheduled;
    private readonly short[] _frameBuffer = new short[LoopbackFrameSamples];
    private int _frameOffset;
    private double _resamplePos;
    private float _prevMonoSample;
    private bool _hasPrevSample;
    private float[] _monoScratch = Array.Empty<float>();

    private MMDevice? _virtualMicDevice;
    private BufferedWaveProvider? _micBuffer;
    private WasapiOut? _micOut;
    private int _micChannels = 1;
    private bool _disposed;

    /// <summary>
    /// Fires a 20ms frame (960 samples) of 48kHz mono signed 16-bit PCM captured from PC audio output.
    /// </summary>
    public event Action<short[]>? PcmFrameCaptured;

    private sealed class WsAudioSink : IDisposable
    {
        public string ConnectionId { get; }
        public Func<byte[], CancellationToken, Task<bool>> SendPacket { get; }
        public Channel<byte[]> Queue { get; }
        public CancellationTokenSource Cts { get; } = new();
        private int _disposed;

        public WsAudioSink(string connectionId, Func<byte[], CancellationToken, Task<bool>> sendPacket)
        {
            ConnectionId = connectionId;
            SendPacket = sendPacket;
            Queue = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(16)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.DropOldest
            });
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            Queue.Writer.TryComplete();
            try { Cts.Cancel(); } catch { }
            Cts.Dispose();
        }
    }

    public AudioStreamService(ILogger<AudioStreamService> logger)
    {
        _logger = logger;
    }

    public bool IsLoopbackActive
    {
        get
        {
            lock (_loopbackLock)
            {
                return _loopbackCapture != null;
            }
        }
    }

    public void StartLoopback(string subscriberId)
    {
        if (string.IsNullOrWhiteSpace(subscriberId))
        {
            return;
        }

        lock (_loopbackLock)
        {
            if (_disposed)
            {
                return;
            }

            _loopbackSubscribers.Add(subscriberId);
            if (_loopbackCapture != null)
            {
                return;
            }

            StartLoopbackLocked();
        }
    }

    public void StopLoopback(string subscriberId)
    {
        if (string.IsNullOrWhiteSpace(subscriberId))
        {
            return;
        }

        WasapiLoopbackCapture? toDispose = null;
        lock (_loopbackLock)
        {
            _loopbackSubscribers.Remove(subscriberId);
            if (_loopbackSubscribers.Count == 0 && _loopbackCapture != null)
            {
                toDispose = DetachLoopbackLocked();
            }
        }

        DisposeCaptureSafely(toDispose);
    }

    /// <summary>
    /// Starts pushing binary "AUD0" + uint32 LE sampleRate + int16 LE PCM packets (24kHz mono, 20ms) over WebSocket.
    /// </summary>
    public void StartWsAudioStream(string connectionId, Func<byte[], CancellationToken, Task<bool>> sendPacket)
    {
        if (string.IsNullOrWhiteSpace(connectionId) || sendPacket == null)
        {
            return;
        }

        if (_disposed)
        {
            return;
        }

        StopWsAudioStream(connectionId);

        var sink = new WsAudioSink(connectionId, sendPacket);
        if (!_wsSinks.TryAdd(connectionId, sink))
        {
            sink.Dispose();
            return;
        }

        StartLoopback(GetWsSubscriberKey(connectionId));
        _logger.LogInformation("Started WS binary audio stream for {ConnectionId} ({SampleRate}Hz mono)", connectionId, WsAudioSampleRate);

        _ = Task.Run(() => PumpWsAudioSinkAsync(sink));
    }

    public void StopWsAudioStream(string connectionId)
    {
        if (string.IsNullOrWhiteSpace(connectionId))
        {
            return;
        }

        if (_wsSinks.TryRemove(connectionId, out var sink))
        {
            sink.Dispose();
            StopLoopback(GetWsSubscriberKey(connectionId));
            _logger.LogInformation("Stopped WS binary audio stream for {ConnectionId}", connectionId);
        }
    }

    /// <summary>
    /// Stops all loopback, WS audio fallback, and virtual mic subscriptions owned by the given connection.
    /// </summary>
    public void StopAllForConnection(string connectionId)
    {
        if (string.IsNullOrWhiteSpace(connectionId))
        {
            return;
        }

        StopWsAudioStream(connectionId);
        StopLoopback(connectionId);
        StopVirtualMic(connectionId);
    }

    /// <summary>
    /// Packs signed 16-bit PCM samples into the binary WS audio wire format:
    /// [0..3] = "AUD0", [4..7] = uint32 LE sample rate, [8..] = int16 LE PCM payload.
    /// </summary>
    public static byte[] PackWsAudioPacket(ReadOnlySpan<short> pcm16, int sampleRate)
    {
        var packet = new byte[WsAudioHeaderSize + pcm16.Length * 2];
        WsAudioMagic.CopyTo(packet, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4, 4), (uint)sampleRate);

        var offset = WsAudioHeaderSize;
        for (int i = 0; i < pcm16.Length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(packet.AsSpan(offset, 2), pcm16[i]);
            offset += 2;
        }

        return packet;
    }

    /// <summary>
    /// Checks whether a supported virtual audio cable render endpoint (e.g., VB-Cable) is active.
    /// </summary>
    public (bool Supported, string? DeviceName) GetMicCapabilities()
    {
        lock (_micLock)
        {
            if (_disposed)
            {
                return (false, null);
            }

            try
            {
                using var device = FindVirtualMicDevice();
                if (device != null)
                {
                    return (true, device.FriendlyName);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to enumerate audio render endpoints for virtual mic detection");
            }

            return (false, null);
        }
    }

    /// <summary>
    /// Opens the detected VB-Cable/virtual render endpoint for incoming iPhone microphone audio.
    /// Returns false safely when no virtual cable device is installed.
    /// </summary>
    public bool StartVirtualMic(string subscriberId)
    {
        if (string.IsNullOrWhiteSpace(subscriberId))
        {
            return false;
        }

        lock (_micLock)
        {
            if (_disposed)
            {
                return false;
            }

            if (_micOut != null && _micBuffer != null)
            {
                _micSubscribers.Add(subscriberId);
                return true;
            }

            MMDevice? device = null;
            WasapiOut? wasapiOut = null;
            try
            {
                device = FindVirtualMicDevice();
                if (device == null)
                {
                    _logger.LogInformation("Virtual mic requested by {SubscriberId}, but no VB-Cable device is installed", subscriberId);
                    return false;
                }

                // Prefer 48kHz 16-bit mono; fall back to stereo duplication if driver rejects mono.
                BufferedWaveProvider buffer;
                int channels = 1;
                try
                {
                    buffer = new BufferedWaveProvider(new WaveFormat(LoopbackSampleRate, 16, 1), TimeSpan.FromMilliseconds(250))
                    {
                        DiscardOnBufferOverflow = true,
                        ReadFully = true
                    };
                    wasapiOut = new WasapiOut(device, AudioClientShareMode.Shared, true, 40);
                    wasapiOut.Init(buffer);
                }
                catch (Exception monoEx)
                {
                    _logger.LogDebug(monoEx, "Virtual mic rejected mono mix init; retrying with stereo");
                    try { wasapiOut?.Dispose(); } catch { }
                    wasapiOut = null;

                    channels = 2;
                    buffer = new BufferedWaveProvider(new WaveFormat(LoopbackSampleRate, 16, 2), TimeSpan.FromMilliseconds(250))
                    {
                        DiscardOnBufferOverflow = true,
                        ReadFully = true
                    };
                    wasapiOut = new WasapiOut(device, AudioClientShareMode.Shared, true, 40);
                    wasapiOut.Init(buffer);
                }

                wasapiOut.Play();

                _virtualMicDevice = device;
                _micBuffer = buffer;
                _micOut = wasapiOut;
                _micChannels = channels;
                _micSubscribers.Add(subscriberId);

                _logger.LogInformation("Started virtual mic output on '{DeviceName}' ({Channels}ch @ {SampleRate}Hz)",
                    device.FriendlyName, channels, LoopbackSampleRate);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to start virtual mic output for {SubscriberId}", subscriberId);
                try { wasapiOut?.Dispose(); } catch { }
                try { device?.Dispose(); } catch { }
                return false;
            }
        }
    }

    public void WriteMicPcm48kMono(short[] pcm)
    {
        if (pcm == null || pcm.Length == 0)
        {
            return;
        }

        BufferedWaveProvider? buffer;
        int channels;
        lock (_micLock)
        {
            buffer = _micBuffer;
            channels = _micChannels;
        }

        if (buffer == null)
        {
            return;
        }

        try
        {
            if (channels == 1)
            {
                var bytes = new byte[pcm.Length * 2];
                for (int i = 0; i < pcm.Length; i++)
                {
                    BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2, 2), pcm[i]);
                }
                buffer.AddSamples(bytes, 0, bytes.Length);
            }
            else
            {
                var bytes = new byte[pcm.Length * 4];
                for (int i = 0; i < pcm.Length; i++)
                {
                    var sample = pcm[i];
                    var offset = i * 4;
                    BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(offset, 2), sample);
                    BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(offset + 2, 2), sample);
                }
                buffer.AddSamples(bytes, 0, bytes.Length);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed writing incoming mic PCM samples to virtual mic buffer");
        }
    }

    public void StopVirtualMic(string subscriberId)
    {
        if (string.IsNullOrWhiteSpace(subscriberId))
        {
            return;
        }

        WasapiOut? outToDispose = null;
        MMDevice? deviceToDispose = null;
        lock (_micLock)
        {
            _micSubscribers.Remove(subscriberId);
            if (_micSubscribers.Count == 0 && (_micOut != null || _virtualMicDevice != null))
            {
                outToDispose = _micOut;
                deviceToDispose = _virtualMicDevice;
                _micOut = null;
                _micBuffer = null;
                _virtualMicDevice = null;
                _micChannels = 1;
                _logger.LogInformation("Stopped virtual mic output (no active subscribers)");
            }
        }

        if (outToDispose != null)
        {
            try { outToDispose.Stop(); } catch { }
            try { outToDispose.Dispose(); } catch { }
        }
        try { deviceToDispose?.Dispose(); } catch { }
    }

    private void StartLoopbackLocked()
    {
        try
        {
            _frameOffset = 0;
            _resamplePos = 0;
            _prevMonoSample = 0;
            _hasPrevSample = false;

            var capture = new WasapiLoopbackCapture();
            capture.DataAvailable += OnLoopbackDataAvailable;
            capture.RecordingStopped += OnLoopbackRecordingStopped;
            capture.StartRecording();
            _loopbackCapture = capture;

            _logger.LogInformation("Started WASAPI loopback capture ({Format})", capture.WaveFormat);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to start WASAPI loopback capture");
            _loopbackCapture = null;
        }
    }

    private WasapiLoopbackCapture? DetachLoopbackLocked()
    {
        var capture = _loopbackCapture;
        _loopbackCapture = null;
        _frameOffset = 0;
        _resamplePos = 0;
        _prevMonoSample = 0;
        _hasPrevSample = false;

        if (capture != null)
        {
            capture.DataAvailable -= OnLoopbackDataAvailable;
            capture.RecordingStopped -= OnLoopbackRecordingStopped;
            _logger.LogInformation("Stopped WASAPI loopback capture (0 subscribers)");
        }

        return capture;
    }

    private static void DisposeCaptureSafely(WasapiLoopbackCapture? capture)
    {
        if (capture == null)
        {
            return;
        }

        try { capture.StopRecording(); } catch { }
        try { capture.Dispose(); } catch { }
    }

    private void OnLoopbackRecordingStopped(object? sender, StoppedEventArgs e)
    {
        bool shouldRestart = false;
        WasapiLoopbackCapture? oldCapture = null;

        lock (_loopbackLock)
        {
            if (ReferenceEquals(_loopbackCapture, sender))
            {
                oldCapture = DetachLoopbackLocked();
                if (!_disposed && _loopbackSubscribers.Count > 0 && !_loopbackRestartScheduled)
                {
                    _loopbackRestartScheduled = true;
                    shouldRestart = true;
                }
            }
        }

        if (e.Exception != null)
        {
            _logger.LogWarning(e.Exception, "WASAPI loopback capture stopped unexpectedly");
        }

        DisposeCaptureSafely(oldCapture);

        if (shouldRestart)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(1000).ConfigureAwait(false);
                    lock (_loopbackLock)
                    {
                        _loopbackRestartScheduled = false;
                        if (!_disposed && _loopbackSubscribers.Count > 0 && _loopbackCapture == null)
                        {
                            StartLoopbackLocked();
                        }
                    }
                }
                catch
                {
                    lock (_loopbackLock)
                    {
                        _loopbackRestartScheduled = false;
                    }
                }
            });
        }
    }

    private void OnLoopbackDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0 || sender is not WasapiLoopbackCapture capture)
        {
            return;
        }

        List<short[]>? readyFrames = null;

        lock (_loopbackLock)
        {
            if (!ReferenceEquals(_loopbackCapture, capture) || _disposed)
            {
                return;
            }

            var format = capture.WaveFormat;
            int channels = Math.Max(1, format.Channels);
            int bytesPerSample = format.BitsPerSample / 8;
            int blockAlign = format.BlockAlign > 0 ? format.BlockAlign : channels * bytesPerSample;
            if (blockAlign <= 0 || bytesPerSample <= 0)
            {
                return;
            }

            int frameCount = e.BytesRecorded / blockAlign;
            if (frameCount <= 0)
            {
                return;
            }

            bool isFloat = IsIeeeFloatFormat(format);
            if (!isFloat && bytesPerSample != 2 && bytesPerSample != 3 && bytesPerSample != 4)
            {
                return;
            }

            if (_monoScratch.Length < frameCount)
            {
                _monoScratch = new float[frameCount];
            }

            var invChannels = 1f / channels;
            var src = e.Buffer;
            for (int f = 0; f < frameCount; f++)
            {
                int frameOffset = f * blockAlign;
                float sum = 0f;
                for (int ch = 0; ch < channels; ch++)
                {
                    int sampleOffset = frameOffset + ch * bytesPerSample;
                    sum += ReadSampleAsFloat(src, sampleOffset, bytesPerSample, isFloat);
                }
                _monoScratch[f] = Math.Clamp(sum * invChannels, -1f, 1f);
            }

            if (format.SampleRate == LoopbackSampleRate)
            {
                for (int i = 0; i < frameCount; i++)
                {
                    PushResampledSample(_monoScratch[i], ref readyFrames);
                }
                _prevMonoSample = _monoScratch[frameCount - 1];
                _hasPrevSample = true;
            }
            else if (format.SampleRate > 0)
            {
                if (!_hasPrevSample)
                {
                    _prevMonoSample = _monoScratch[0];
                    _hasPrevSample = true;
                }

                double step = (double)format.SampleRate / LoopbackSampleRate;
                while (_resamplePos < frameCount - 1)
                {
                    int idx = (int)Math.Floor(_resamplePos);
                    float frac = (float)(_resamplePos - idx);
                    float s0 = idx < 0 ? _prevMonoSample : _monoScratch[idx];
                    float s1 = _monoScratch[idx + 1];
                    PushResampledSample(s0 + (s1 - s0) * frac, ref readyFrames);
                    _resamplePos += step;
                }

                _resamplePos -= frameCount;
                _prevMonoSample = _monoScratch[frameCount - 1];
            }
        }

        if (readyFrames == null)
        {
            return;
        }

        var handlers = PcmFrameCaptured;
        bool hasWsSinks = !_wsSinks.IsEmpty;

        foreach (var frame in readyFrames)
        {
            if (handlers != null)
            {
                try
                {
                    handlers.Invoke(frame);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "PcmFrameCaptured subscriber threw an exception");
                }
            }

            if (hasWsSinks)
            {
                EnqueueWsAudioFrame(frame);
            }
        }
    }

    private void PushResampledSample(float sample, ref List<short[]>? readyFrames)
    {
        float scaled = Math.Clamp(sample * 32767f, short.MinValue, short.MaxValue);
        _frameBuffer[_frameOffset++] = (short)MathF.Round(scaled);

        if (_frameOffset >= LoopbackFrameSamples)
        {
            var frame = new short[LoopbackFrameSamples];
            Array.Copy(_frameBuffer, frame, LoopbackFrameSamples);
            _frameOffset = 0;

            readyFrames ??= new List<short[]>(4);
            readyFrames.Add(frame);
        }
    }

    private void EnqueueWsAudioFrame(short[] pcm48kMono)
    {
        // 2:1 box-filter decimation from 48kHz -> 24kHz (480 samples / 20ms)
        int outLen = pcm48kMono.Length / 2;
        var downsampled = new short[outLen];
        for (int i = 0; i < outLen; i++)
        {
            downsampled[i] = (short)((pcm48kMono[i * 2] + pcm48kMono[i * 2 + 1]) / 2);
        }

        var packet = PackWsAudioPacket(downsampled, WsAudioSampleRate);
        foreach (var kv in _wsSinks)
        {
            kv.Value.Queue.Writer.TryWrite(packet);
        }
    }

    private async Task PumpWsAudioSinkAsync(WsAudioSink sink)
    {
        try
        {
            var reader = sink.Queue.Reader;
            var ct = sink.Cts.Token;
            while (await reader.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                while (reader.TryRead(out var packet))
                {
                    bool sent = await sink.SendPacket(packet, ct).ConfigureAwait(false);
                    if (!sent)
                    {
                        StopWsAudioStream(sink.ConnectionId);
                        return;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "WS audio pump ended for {ConnectionId}", sink.ConnectionId);
            StopWsAudioStream(sink.ConnectionId);
        }
    }

    private MMDevice? FindVirtualMicDevice()
    {
        var endpoints = _deviceEnumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
        MMDevice? matched = null;

        foreach (var device in endpoints)
        {
            if (matched == null && IsVirtualMicName(device.FriendlyName))
            {
                matched = device;
            }
            else
            {
                try { device.Dispose(); } catch { }
            }
        }

        return matched;
    }

    private static bool IsVirtualMicName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        foreach (var pattern in VirtualMicPatterns)
        {
            if (name.Contains(pattern, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsIeeeFloatFormat(WaveFormat format)
    {
        if (format.Encoding == WaveFormatEncoding.IeeeFloat && format.BitsPerSample == 32)
        {
            return true;
        }

        if (format is WaveFormatExtensible ext)
        {
            if (ext.SubFormat == MediaSubtypeIeeeFloat && ext.BitsPerSample == 32)
            {
                return true;
            }

            if (ext.SubFormat == MediaSubtypePcm)
            {
                return false;
            }
        }

        return false;
    }

    private static float ReadSampleAsFloat(byte[] buffer, int offset, int bytesPerSample, bool isFloat)
    {
        if (isFloat)
        {
            return BitConverter.ToSingle(buffer, offset);
        }

        return bytesPerSample switch
        {
            2 => BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(offset, 2)) / 32768f,
            3 => ReadInt24LittleEndian(buffer.AsSpan(offset, 3)) / 8388608f,
            4 => BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(offset, 4)) / 2147483648f,
            _ => 0f
        };
    }

    private static int ReadInt24LittleEndian(ReadOnlySpan<byte> span)
    {
        int value = span[0] | (span[1] << 8) | (span[2] << 16);
        if ((value & 0x800000) != 0)
        {
            value |= unchecked((int)0xFF000000);
        }
        return value;
    }

    private static string GetWsSubscriberKey(string connectionId) => $"ws:{connectionId}";

    public void Dispose()
    {
        lock (_loopbackLock)
        {
            lock (_micLock)
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
            }
        }

        foreach (var connectionId in _wsSinks.Keys.ToList())
        {
            StopWsAudioStream(connectionId);
        }

        WasapiLoopbackCapture? captureToDispose;
        lock (_loopbackLock)
        {
            _loopbackSubscribers.Clear();
            captureToDispose = DetachLoopbackLocked();
        }
        DisposeCaptureSafely(captureToDispose);

        WasapiOut? micOut;
        MMDevice? micDevice;
        lock (_micLock)
        {
            _micSubscribers.Clear();
            micOut = _micOut;
            micDevice = _virtualMicDevice;
            _micOut = null;
            _micBuffer = null;
            _virtualMicDevice = null;
            _deviceEnumerator.Dispose();
        }

        if (micOut != null)
        {
            try { micOut.Stop(); } catch { }
            try { micOut.Dispose(); } catch { }
        }
        try { micDevice?.Dispose(); } catch { }
    }
}
#pragma warning restore CS0618
