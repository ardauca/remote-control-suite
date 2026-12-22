import { create } from 'zustand';
import { wsClient } from './wsClient';
import {
  WebRtcCapabilitiesPayload,
  WebRtcIceCandidatePayload,
  WebRtcSdpPayload
} from './protocolTypes';

export type AudioOutMode = 'none' | 'webrtc' | 'ws-pcm';

interface WebRtcState {
  capabilities: WebRtcCapabilitiesPayload | null;
  audioOutActive: boolean;
  audioOutMode: AudioOutMode;
  micInActive: boolean;
  videoActive: boolean;
  remoteVideoStream: MediaStream | null;
  audioError: string | null;
  videoHint: string | null;

  setStatePartial: (partial: Partial<WebRtcState>) => void;
}

export const useWebRtcStore = create<WebRtcState>((set) => ({
  capabilities: null,
  audioOutActive: false,
  audioOutMode: 'none',
  micInActive: false,
  videoActive: false,
  remoteVideoStream: null,
  audioError: null,
  videoHint: null,

  setStatePartial: (partial) => set(partial)
}));

class WebRtcMediaClient {
  private listenersReady = false;
  private pc: RTCPeerConnection | null = null;
  private audioEl: HTMLAudioElement | null = null;
  private audioCtx: AudioContext | null = null;
  private nextPlayTime = 0;
  private micStream: MediaStream | null = null;
  private pendingIce: RTCIceCandidateInit[] = [];
  private wsAudioUnsub: (() => void) | null = null;
  private audioFallbackTimer: number | null = null;

  private ensureListeners() {
    if (this.listenersReady) return;
    this.listenersReady = true;

    wsClient.on('webrtc.capabilities', (envelope) => {
      const caps = envelope.payload as WebRtcCapabilitiesPayload | undefined;
      if (!caps) return;
      useWebRtcStore.getState().setStatePartial({
        capabilities: caps,
        videoHint: caps.videoSupported ? null : (caps.reason || null)
      });
    });

    wsClient.on('webrtc.answer', async (envelope) => {
      const payload = envelope.payload as WebRtcSdpPayload | undefined;
      if (!payload?.sdp || !this.pc) return;
      try {
        await this.pc.setRemoteDescription({ type: 'answer', sdp: payload.sdp });
        while (this.pendingIce.length > 0) {
          const cand = this.pendingIce.shift()!;
          await this.pc.addIceCandidate(cand).catch(() => {});
        }
      } catch (err) {
        useWebRtcStore.getState().setStatePartial({ audioError: String(err) });
      }
    });

    wsClient.on('webrtc.ice', async (envelope) => {
      const payload = envelope.payload as WebRtcIceCandidatePayload | undefined;
      if (!payload?.candidate || !this.pc) return;
      const init: RTCIceCandidateInit = {
        candidate: payload.candidate,
        sdpMid: payload.sdpMid ?? undefined,
        sdpMLineIndex: payload.sdpMLineIndex ?? undefined
      };
      if (this.pc.remoteDescription) {
        await this.pc.addIceCandidate(init).catch(() => {});
      } else {
        this.pendingIce.push(init);
      }
    });
  }

  public requestCapabilities() {
    this.ensureListeners();
    if (wsClient.isConnected()) {
      wsClient.send('command', 'webrtc.capabilities', {});
    }
  }

  private ensureAudioContext(): AudioContext | null {
    if (typeof window === 'undefined') return null;
    const AudioCtx = window.AudioContext || (window as unknown as { webkitAudioContext?: typeof AudioContext }).webkitAudioContext;
    if (!AudioCtx) return null;
    if (!this.audioCtx) {
      this.audioCtx = new AudioCtx();
    }
    if (this.audioCtx.state === 'suspended') {
      this.audioCtx.resume().catch(() => {});
    }
    return this.audioCtx;
  }

  private ensureAudioElement(): HTMLAudioElement | null {
    if (typeof document === 'undefined') return null;
    if (!this.audioEl) {
      this.audioEl = document.createElement('audio');
      this.audioEl.autoplay = true;
      this.audioEl.setAttribute('playsinline', 'true');
      this.audioEl.style.display = 'none';
      document.body.appendChild(this.audioEl);
    }
    return this.audioEl;
  }

  private startWsPcmFallback() {
    if (this.audioFallbackTimer !== null) {
      window.clearTimeout(this.audioFallbackTimer);
      this.audioFallbackTimer = null;
    }

    this.closePeerConnectionOnly();
    this.ensureAudioContext();
    this.nextPlayTime = 0;

    if (!this.wsAudioUnsub) {
      this.wsAudioUnsub = wsClient.onAudioBinary((buffer) => {
        this.handleWsAudioPacket(buffer);
      });
    }

    wsClient.send('command', 'audio.start', {});
    useWebRtcStore.getState().setStatePartial({
      audioOutActive: true,
      audioOutMode: 'ws-pcm',
      audioError: null
    });
  }

  private handleWsAudioPacket(buffer: ArrayBuffer) {
    // Magic "AUD0" (4 bytes) + uint32 LE sampleRate (4 bytes) + int16 LE mono PCM
    if (buffer.byteLength <= 8) return;
    const ctx = this.audioCtx;
    if (!ctx) return;

    const view = new DataView(buffer);
    const sampleRate = view.getUint32(4, true);
    if (!sampleRate || sampleRate < 8000 || sampleRate > 96000) return;

    const byteCount = buffer.byteLength - 8;
    const sampleCount = Math.floor(byteCount / 2);
    if (sampleCount <= 0) return;

    const audioBuf = ctx.createBuffer(1, sampleCount, sampleRate);
    const channel = audioBuf.getChannelData(0);
    for (let i = 0; i < sampleCount; i += 1) {
      channel[i] = view.getInt16(8 + i * 2, true) / 32768.0;
    }

    const src = ctx.createBufferSource();
    src.buffer = audioBuf;
    src.connect(ctx.destination);

    const now = ctx.currentTime;
    if (this.nextPlayTime < now || this.nextPlayTime - now > 0.6) {
      this.nextPlayTime = now + 0.04;
    }
    src.start(this.nextPlayTime);
    this.nextPlayTime += audioBuf.duration;
  }

  private closePeerConnectionOnly() {
    if (this.pc) {
      try {
        this.pc.onicecandidate = null;
        this.pc.ontrack = null;
        this.pc.onconnectionstatechange = null;
        this.pc.close();
      } catch {
        // ignore
      }
      this.pc = null;
    }
    this.pendingIce = [];
    if (this.audioEl) {
      this.audioEl.srcObject = null;
    }
  }

  private async createOfferAndSend(opts: { enableAudioOut: boolean; enableMicIn: boolean; monitorIndex?: number }) {
    this.ensureListeners();
    this.closePeerConnectionOnly();

    const pc = new RTCPeerConnection({ iceServers: [] });
    this.pc = pc;

    pc.onicecandidate = (ev) => {
      if (ev.candidate) {
        wsClient.send('command', 'webrtc.ice', {
          candidate: ev.candidate.candidate,
          sdpMid: ev.candidate.sdpMid,
          sdpMLineIndex: ev.candidate.sdpMLineIndex
        });
      }
    };

    pc.ontrack = (ev) => {
      const stream = ev.streams[0] ?? new MediaStream([ev.track]);
      if (ev.track.kind === 'audio') {
        const el = this.ensureAudioElement();
        if (el) {
          el.srcObject = stream;
          el.play().catch(() => {});
        }
        if (this.audioFallbackTimer !== null) {
          window.clearTimeout(this.audioFallbackTimer);
          this.audioFallbackTimer = null;
        }
        useWebRtcStore.getState().setStatePartial({
          audioOutActive: true,
          audioOutMode: 'webrtc',
          audioError: null
        });
      } else if (ev.track.kind === 'video') {
        useWebRtcStore.getState().setStatePartial({
          videoActive: true,
          remoteVideoStream: stream
        });
      }
    };

    pc.onconnectionstatechange = () => {
      const st = pc.connectionState;
      if (st === 'failed' || st === 'disconnected') {
        if (useWebRtcStore.getState().audioOutMode === 'webrtc' && opts.enableAudioOut) {
          this.startWsPcmFallback();
        }
      }
    };

    if (opts.enableMicIn && this.micStream) {
      this.micStream.getAudioTracks().forEach((track) => pc.addTrack(track, this.micStream!));
    } else if (opts.enableAudioOut) {
      pc.addTransceiver('audio', { direction: 'recvonly' });
    }

    const offer = await pc.createOffer();
    await pc.setLocalDescription(offer);

    wsClient.send('command', 'webrtc.offer', {
      sdp: offer.sdp || '',
      enableAudioOut: opts.enableAudioOut,
      enableMicIn: opts.enableMicIn,
      monitorIndex: opts.monitorIndex ?? 0
    });
  }

  public async startAudioOut() {
    this.ensureListeners();
    this.ensureAudioContext();
    useWebRtcStore.getState().setStatePartial({ audioError: null });

    // Over plain HTTP LAN on iOS Safari, jump straight to instant WS PCM ("AUD0") fallback
    if (typeof RTCPeerConnection === 'undefined' || !window.isSecureContext) {
      this.startWsPcmFallback();
      return;
    }

    try {
      await this.createOfferAndSend({
        enableAudioOut: true,
        enableMicIn: Boolean(this.micStream)
      });

      useWebRtcStore.getState().setStatePartial({
        audioOutActive: true,
        audioOutMode: 'webrtc'
      });

      // Fallback cleanly to WS PCM if WebRTC audio track doesn't arrive within 2.5s
      this.audioFallbackTimer = window.setTimeout(() => {
        this.audioFallbackTimer = null;
        if (!this.audioEl?.srcObject) {
          this.startWsPcmFallback();
        }
      }, 2500);
    } catch {
      this.startWsPcmFallback();
    }
  }

  public stopAudioOut() {
    if (this.audioFallbackTimer !== null) {
      window.clearTimeout(this.audioFallbackTimer);
      this.audioFallbackTimer = null;
    }
    if (this.wsAudioUnsub) {
      this.wsAudioUnsub();
      this.wsAudioUnsub = null;
      if (wsClient.isConnected()) {
        wsClient.send('command', 'audio.stop', {});
      }
    }
    if (!this.micStream && !useWebRtcStore.getState().videoActive) {
      this.closePeerConnectionOnly();
      if (wsClient.isConnected()) {
        wsClient.send('command', 'webrtc.stop', {});
      }
    } else if (this.audioEl) {
      this.audioEl.srcObject = null;
    }
    useWebRtcStore.getState().setStatePartial({
      audioOutActive: false,
      audioOutMode: 'none'
    });
  }

  public async startMicIn(): Promise<{ ok: boolean; error?: string }> {
    this.ensureListeners();
    if (!window.isSecureContext || !navigator.mediaDevices?.getUserMedia) {
      const err = 'secure_context';
      useWebRtcStore.getState().setStatePartial({ audioError: err });
      return { ok: false, error: err };
    }

    const caps = useWebRtcStore.getState().capabilities;
    if (caps && !caps.micInSupported) {
      return { ok: false, error: 'no_virtual_mic' };
    }

    try {
      const stream = await navigator.mediaDevices.getUserMedia({
        audio: {
          echoCancellation: true,
          noiseSuppression: true,
          autoGainControl: true
        }
      });
      this.micStream = stream;
      const keepAudioOut = useWebRtcStore.getState().audioOutActive && useWebRtcStore.getState().audioOutMode === 'webrtc';
      await this.createOfferAndSend({ enableAudioOut: keepAudioOut, enableMicIn: true });
      useWebRtcStore.getState().setStatePartial({ micInActive: true, audioError: null });
      return { ok: true };
    } catch (err) {
      const msg = err instanceof Error ? err.message : String(err);
      useWebRtcStore.getState().setStatePartial({ audioError: msg });
      return { ok: false, error: msg };
    }
  }

  public stopMicIn() {
    if (this.micStream) {
      this.micStream.getTracks().forEach((tr) => tr.stop());
      this.micStream = null;
    }
    if (useWebRtcStore.getState().audioOutMode !== 'webrtc' && !useWebRtcStore.getState().videoActive) {
      this.closePeerConnectionOnly();
      if (wsClient.isConnected()) {
        wsClient.send('command', 'webrtc.stop', {});
      }
    }
    useWebRtcStore.getState().setStatePartial({ micInActive: false });
  }

  public stopAll() {
    this.stopAudioOut();
    this.stopMicIn();
    useWebRtcStore.getState().setStatePartial({ videoActive: false, remoteVideoStream: null });
  }
}

export const webrtcClient = new WebRtcMediaClient();
