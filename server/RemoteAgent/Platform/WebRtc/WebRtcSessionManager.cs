using System.Collections.Concurrent;
using System.Net;
using Concentus;
using Concentus.Enums;
using Microsoft.Extensions.Logging;
using RemoteAgent.Platform.Audio;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;

namespace RemoteAgent.Platform.WebRtc;

/// <summary>
/// Manages per-connection SIPSorcery WebRTC sessions for Opus (and PCMU fallback) two-way audio:
/// PC loopback output -> WebRTC audio track, and optional iPhone mic -> VB-Cable virtual mic.
/// </summary>
public sealed class WebRtcSessionManager : IDisposable
{
    private const uint OpusFrameDurationRtpUnits = AudioStreamService.LoopbackFrameSamples; // 960 @ 48kHz (20ms)
    private const uint PcmuFrameDurationRtpUnits = 160; // 160 @ 8kHz (20ms)
    private const int MaxOpusPacketBytes = 1275;
    private const int MaxOpusDecodeSamples = 5760; // 120ms max @ 48kHz

    private readonly ILogger<WebRtcSessionManager> _logger;
    private readonly AudioStreamService _audioStreamService;
    private readonly ConcurrentDictionary<string, WebRtcPeerSession> _sessions = new(StringComparer.Ordinal);
    private bool _disposed;

    /// <summary>
    /// Raised whenever a local ICE candidate is gathered for an active connection.
    /// Parameters: (connectionId, iceCandidatePayload).
    /// </summary>
    public event Action<string, WebRtcIceCandidatePayload>? IceCandidateReady;

    private sealed class WebRtcPeerSession : IDisposable
    {
        public string ConnectionId { get; }
        public RTCPeerConnection PeerConnection { get; }
        public bool AudioOutEnabled { get; }
        public bool MicInEnabled { get; }
        public string LoopbackKey { get; }
        public string MicKey { get; }

        public object EncoderLock { get; } = new();
        public object DecoderLock { get; } = new();
        public IOpusEncoder? OpusEncoder { get; set; }
        public IOpusDecoder? OpusDecoder { get; set; }
        public byte[] OpusEncodeBuffer { get; } = new byte[MaxOpusPacketBytes];
        public short[] OpusDecodeBuffer { get; } = new short[MaxOpusDecodeSamples];

        public volatile string NegotiatedCodec = "OPUS";
        public volatile int NegotiatedPayloadType = -1;
        public Action<short[]>? LoopbackHandler;
        public bool LoopbackStarted;
        public bool VirtualMicStarted;

        private int _disposed;

        public WebRtcPeerSession(
            string connectionId,
            RTCPeerConnection peerConnection,
            bool audioOutEnabled,
            bool micInEnabled)
        {
            ConnectionId = connectionId;
            PeerConnection = peerConnection;
            AudioOutEnabled = audioOutEnabled;
            MicInEnabled = micInEnabled;
            LoopbackKey = $"webrtc:{connectionId}";
            MicKey = $"webrtc-mic:{connectionId}";
        }

        public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            try
            {
                PeerConnection.Close("session stopped");
            }
            catch
            {
                // Ignore close exceptions during cleanup.
            }
        }
    }

    public WebRtcSessionManager(
        ILogger<WebRtcSessionManager> logger,
        AudioStreamService audioStreamService)
    {
        _logger = logger;
        _audioStreamService = audioStreamService;
    }

    public WebRtcCapabilitiesPayload GetCapabilities()
    {
        var (micSupported, virtualMicDevice) = _audioStreamService.GetMicCapabilities();
        return new WebRtcCapabilitiesPayload
        {
            VideoSupported = false,
            VideoCodec = null,
            AudioOutSupported = true,
            MicInSupported = micSupported,
            VirtualMicDevice = virtualMicDevice,
            Reason = "Native H.264 encoder unavailable; using DXGI adaptive stream"
        };
    }

    public async Task<WebRtcSdpPayload?> HandleOfferAsync(
        string connectionId,
        string sdp,
        bool enableAudioOut,
        bool enableMicIn,
        int monitorIndex = 0,
        CancellationToken ct = default)
    {
        if (_disposed || string.IsNullOrWhiteSpace(connectionId) || string.IsNullOrWhiteSpace(sdp))
        {
            return null;
        }

        _ = monitorIndex; // Reserved for future native video track support.

        StopSession(connectionId);

        var (micCapable, _) = _audioStreamService.GetMicCapabilities();
        bool activeMicIn = enableMicIn && micCapable;

        if (!enableAudioOut && !activeMicIn)
        {
            _logger.LogInformation("WebRTC offer ignored for {ConnectionId}: neither audioOut nor supported micIn enabled", connectionId);
            return null;
        }

        RTCPeerConnection? pc = null;
        WebRtcPeerSession? session = null;

        try
        {
            // LAN and Tailscale peers connect directly via host candidates without external STUN latency.
            var config = new RTCConfiguration
            {
                iceServers = new List<RTCIceServer>()
            };

            pc = new RTCPeerConnection(config);
            session = new WebRtcPeerSession(connectionId, pc, enableAudioOut, activeMicIn);

            var trackStatus = (enableAudioOut, activeMicIn) switch
            {
                (true, true) => MediaStreamStatusEnum.SendRecv,
                (true, false) => MediaStreamStatusEnum.SendOnly,
                (false, true) => MediaStreamStatusEnum.RecvOnly,
                _ => MediaStreamStatusEnum.Inactive
            };

            var audioFormats = new List<AudioFormat>
            {
                AudioCommonlyUsedFormats.OpusWebRTC,
                new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMU)
            };

            var audioTrack = new MediaStreamTrack(audioFormats, trackStatus);
            pc.addTrack(audioTrack);

            var capturedSession = session;

            pc.OnAudioFormatsNegotiated += formats =>
            {
                var chosen = formats.FirstOrDefault();
                if (chosen.FormatName != null)
                {
                    capturedSession.NegotiatedCodec = chosen.FormatName.ToUpperInvariant();
                    capturedSession.NegotiatedPayloadType = chosen.FormatID;
                    _logger.LogInformation("WebRTC audio negotiated for {ConnectionId}: {Codec} (PT {PayloadType}, {ClockRate}Hz)",
                        connectionId, capturedSession.NegotiatedCodec, chosen.FormatID, chosen.ClockRate);
                }
            };

            pc.onicecandidate += candidate =>
            {
                if (candidate == null || string.IsNullOrEmpty(candidate.candidate))
                {
                    return;
                }

                if (!_sessions.TryGetValue(connectionId, out var current) || !ReferenceEquals(current, capturedSession))
                {
                    return;
                }

                IceCandidateReady?.Invoke(connectionId, new WebRtcIceCandidatePayload
                {
                    Candidate = candidate.candidate,
                    SdpMid = candidate.sdpMid,
                    SdpMLineIndex = candidate.sdpMLineIndex
                });
            };

            pc.onconnectionstatechange += state =>
            {
                _logger.LogInformation("WebRTC connection state for {ConnectionId}: {State}", connectionId, state);
                if (state is RTCPeerConnectionState.failed or RTCPeerConnectionState.closed)
                {
                    if (_sessions.TryGetValue(connectionId, out var current) && ReferenceEquals(current, capturedSession))
                    {
                        StopSession(connectionId);
                    }
                }
            };

            if (activeMicIn)
            {
                capturedSession.OpusDecoder = OpusCodecFactory.CreateDecoder(AudioStreamService.LoopbackSampleRate, 1);
                pc.OnRtpPacketReceived += (IPEndPoint _, SDPMediaTypesEnum mediaType, RTPPacket rtpPacket) =>
                {
                    HandleIncomingRtpPacket(capturedSession, mediaType, rtpPacket);
                };
            }

            if (enableAudioOut)
            {
                capturedSession.OpusEncoder = OpusCodecFactory.CreateEncoder(
                    AudioStreamService.LoopbackSampleRate,
                    1,
                    OpusApplication.OPUS_APPLICATION_AUDIO);
            }

            _sessions[connectionId] = session;

            var offerInit = new RTCSessionDescriptionInit
            {
                type = RTCSdpType.offer,
                sdp = sdp
            };

            var setRemoteResult = pc.setRemoteDescription(offerInit);
            if (setRemoteResult != SetDescriptionResultEnum.OK)
            {
                _logger.LogWarning("WebRTC setRemoteDescription failed for {ConnectionId}: {Result}", connectionId, setRemoteResult);
                StopSession(connectionId);
                return null;
            }

            ct.ThrowIfCancellationRequested();

            var answer = pc.createAnswer(null);
            await pc.setLocalDescription(answer).ConfigureAwait(false);

            ct.ThrowIfCancellationRequested();

            // Activate audio pipelines only after SDP negotiation succeeds.
            if (enableAudioOut)
            {
                Action<short[]> handler = pcm => HandleLoopbackFrame(capturedSession, pcm);
                capturedSession.LoopbackHandler = handler;
                _audioStreamService.PcmFrameCaptured += handler;
                _audioStreamService.StartLoopback(capturedSession.LoopbackKey);
                capturedSession.LoopbackStarted = true;
            }

            if (activeMicIn)
            {
                capturedSession.VirtualMicStarted = _audioStreamService.StartVirtualMic(capturedSession.MicKey);
            }

            _logger.LogInformation("WebRTC session established for {ConnectionId} (audioOut={AudioOut}, micIn={MicIn}, codec={Codec})",
                connectionId, enableAudioOut, capturedSession.VirtualMicStarted, capturedSession.NegotiatedCodec);

            return new WebRtcSdpPayload
            {
                Type = "answer",
                Sdp = pc.localDescription?.sdp?.ToString() ?? answer.sdp ?? string.Empty
            };
        }
        catch (OperationCanceledException)
        {
            if (session != null)
            {
                StopSession(connectionId);
            }
            else
            {
                try { pc?.Close("cancelled"); } catch { }
            }
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to handle WebRTC offer for {ConnectionId}", connectionId);
            if (session != null)
            {
                StopSession(connectionId);
            }
            else
            {
                try { pc?.Close("offer failed"); } catch { }
            }
            return null;
        }
    }

    public void AddIceCandidate(string connectionId, string candidate, string? sdpMid, int? sdpMLineIndex)
    {
        if (string.IsNullOrWhiteSpace(connectionId) || string.IsNullOrWhiteSpace(candidate))
        {
            return;
        }

        if (!_sessions.TryGetValue(connectionId, out var session) || session.IsDisposed)
        {
            return;
        }

        try
        {
            session.PeerConnection.addIceCandidate(new RTCIceCandidateInit
            {
                candidate = candidate,
                sdpMid = sdpMid,
                sdpMLineIndex = (ushort)Math.Max(0, sdpMLineIndex ?? 0)
            });
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed adding ICE candidate for {ConnectionId}", connectionId);
        }
    }

    public void StopSession(string connectionId)
    {
        if (string.IsNullOrWhiteSpace(connectionId))
        {
            return;
        }

        if (!_sessions.TryRemove(connectionId, out var session))
        {
            return;
        }

        if (session.LoopbackHandler != null)
        {
            _audioStreamService.PcmFrameCaptured -= session.LoopbackHandler;
            session.LoopbackHandler = null;
        }

        if (session.LoopbackStarted)
        {
            session.LoopbackStarted = false;
            _audioStreamService.StopLoopback(session.LoopbackKey);
        }

        if (session.VirtualMicStarted)
        {
            session.VirtualMicStarted = false;
            _audioStreamService.StopVirtualMic(session.MicKey);
        }

        session.Dispose();
        _logger.LogInformation("Stopped WebRTC session for {ConnectionId}", connectionId);
    }

    private void HandleLoopbackFrame(WebRtcPeerSession session, short[] pcm48kMono)
    {
        if (session.IsDisposed || session.PeerConnection.connectionState != RTCPeerConnectionState.connected)
        {
            return;
        }

        try
        {
            if (string.Equals(session.NegotiatedCodec, "PCMU", StringComparison.OrdinalIgnoreCase))
            {
                var pcmu = EncodePcmuFrom48k(pcm48kMono);
                session.PeerConnection.SendAudio(PcmuFrameDurationRtpUnits, pcmu);
                return;
            }

            var encoder = session.OpusEncoder;
            if (encoder == null)
            {
                return;
            }

            byte[] packet;
            lock (session.EncoderLock)
            {
                if (session.IsDisposed)
                {
                    return;
                }

                int encodedBytes = encoder.Encode(
                    pcm48kMono.AsSpan(),
                    AudioStreamService.LoopbackFrameSamples,
                    session.OpusEncodeBuffer.AsSpan(),
                    session.OpusEncodeBuffer.Length);

                if (encodedBytes <= 0)
                {
                    return;
                }

                packet = new byte[encodedBytes];
                Buffer.BlockCopy(session.OpusEncodeBuffer, 0, packet, 0, encodedBytes);
            }

            session.PeerConnection.SendAudio(OpusFrameDurationRtpUnits, packet);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed sending WebRTC audio frame for {ConnectionId}", session.ConnectionId);
        }
    }

    private void HandleIncomingRtpPacket(WebRtcPeerSession session, SDPMediaTypesEnum mediaType, RTPPacket rtpPacket)
    {
        if (session.IsDisposed || !session.VirtualMicStarted || mediaType != SDPMediaTypesEnum.audio)
        {
            return;
        }

        var payload = rtpPacket.Payload;
        if (payload == null || payload.Length == 0)
        {
            return;
        }

        try
        {
            if (session.NegotiatedPayloadType >= 0 && rtpPacket.Header.PayloadType != session.NegotiatedPayloadType)
            {
                return;
            }

            bool isPcmu = rtpPacket.Header.PayloadType == 0 ||
                          string.Equals(session.NegotiatedCodec, "PCMU", StringComparison.OrdinalIgnoreCase);

            if (isPcmu)
            {
                var pcm48k = DecodePcmuTo48k(payload);
                _audioStreamService.WriteMicPcm48kMono(pcm48k);
                return;
            }

            var decoder = session.OpusDecoder;
            if (decoder == null)
            {
                return;
            }

            short[] pcm;
            lock (session.DecoderLock)
            {
                if (session.IsDisposed)
                {
                    return;
                }

                int decodedSamples = decoder.Decode(
                    payload.AsSpan(),
                    session.OpusDecodeBuffer.AsSpan(),
                    session.OpusDecodeBuffer.Length,
                    false);

                if (decodedSamples <= 0)
                {
                    return;
                }

                pcm = new short[decodedSamples];
                Array.Copy(session.OpusDecodeBuffer, pcm, decodedSamples);
            }

            _audioStreamService.WriteMicPcm48kMono(pcm);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed decoding incoming WebRTC audio packet for {ConnectionId}", session.ConnectionId);
        }
    }

    private static byte[] EncodePcmuFrom48k(short[] pcm48kMono)
    {
        int outLen = pcm48kMono.Length / 6;
        var ulaw = new byte[outLen];
        for (int i = 0; i < outLen; i++)
        {
            int sum = 0;
            int baseIdx = i * 6;
            for (int k = 0; k < 6; k++)
            {
                sum += pcm48kMono[baseIdx + k];
            }
            ulaw[i] = LinearToMuLaw((short)(sum / 6));
        }
        return ulaw;
    }

    private static short[] DecodePcmuTo48k(byte[] ulaw)
    {
        var pcm48k = new short[ulaw.Length * 6];
        for (int i = 0; i < ulaw.Length; i++)
        {
            short sample = MuLawToLinear(ulaw[i]);
            int baseIdx = i * 6;
            for (int k = 0; k < 6; k++)
            {
                pcm48k[baseIdx + k] = sample;
            }
        }
        return pcm48k;
    }

    private static byte LinearToMuLaw(short sample)
    {
        const int Bias = 0x84;
        const int Clip = 32635;

        int sign = (sample >> 8) & 0x80;
        if (sign != 0) sample = (short)-sample;
        if (sample > Clip) sample = Clip;

        int pcm = sample + Bias;
        int exponent = 7;
        for (int expMask = 0x4000; (pcm & expMask) == 0 && exponent > 0; exponent--, expMask >>= 1) { }
        int mantissa = (pcm >> (exponent + 3)) & 0x0F;
        return (byte)~(sign | (exponent << 4) | mantissa);
    }

    private static short MuLawToLinear(byte ulaw)
    {
        ulaw = (byte)~ulaw;
        int sign = ulaw & 0x80;
        int exponent = (ulaw >> 4) & 0x07;
        int mantissa = ulaw & 0x0F;
        int sample = ((mantissa << 3) + 0x84) << exponent;
        sample -= 0x84;
        return (short)(sign != 0 ? -sample : sample);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        foreach (var connectionId in _sessions.Keys.ToList())
        {
            StopSession(connectionId);
        }
    }
}
