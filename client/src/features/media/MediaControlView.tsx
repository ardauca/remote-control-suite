import React, { useEffect } from 'react';
import { useMediaStore } from '../../stores/mediaStore';
import { useConnectionStore } from '../../stores/connectionStore';
import { wsClient } from '../../protocol/wsClient';
import { webrtcClient, useWebRtcStore } from '../../protocol/webrtcClient';
import { useTranslation } from '../../i18n/useTranslation';
import { StreamDeckGrid } from '../deck/StreamDeckGrid';
import {
  Play,
  Pause,
  SkipBack,
  SkipForward,
  Square,
  Volume2,
  VolumeX,
  Volume1,
  Music,
  Sliders,
  RefreshCw,
  AppWindow,
  Mic,
  MicOff,
  Headphones,
  Info
} from 'lucide-react';

export const MediaControlView: React.FC = () => {
  const { t } = useTranslation();
  const { 
    volumeState, 
    nowPlaying, 
    setMasterVolume, 
    toggleMasterMute, 
    setSessionVolume, 
    toggleSessionMute, 
    executeMediaAction 
  } = useMediaStore();

  const connectionStatus = useConnectionStore((s) => s.status);
  const isAuthenticated = useConnectionStore((s) => s.isAuthenticated);

  const webrtcCaps = useWebRtcStore((s) => s.capabilities);
  const audioOutActive = useWebRtcStore((s) => s.audioOutActive);
  const audioOutMode = useWebRtcStore((s) => s.audioOutMode);
  const micInActive = useWebRtcStore((s) => s.micInActive);
  const audioError = useWebRtcStore((s) => s.audioError);

  // Poll / request state on mount and when connection/auth becomes active
  useEffect(() => {
    if (connectionStatus === 'connected' && isAuthenticated) {
      wsClient.send('command', 'volume.requestState', {});
      wsClient.send('command', 'media.requestNowPlaying', {});
      webrtcClient.requestCapabilities();
    } else if (connectionStatus !== 'connected') {
      webrtcClient.stopAll();
    }
  }, [connectionStatus, isAuthenticated]);

  const masterVol = volumeState?.masterVolume ?? 50;
  const isMuted = volumeState?.isMuted ?? false;
  const sessions = volumeState?.sessions ?? [];

  const handleMasterChange = (e: React.ChangeEvent<HTMLInputElement>) => {
    const val = parseFloat(e.target.value);
    setMasterVolume(val);
    if ('vibrate' in navigator) {
      navigator.vibrate(5);
    }
  };

  const handlePresetClick = (val: number) => {
    setMasterVolume(val, val === 0);
    if ('vibrate' in navigator) {
      navigator.vibrate(10);
    }
  };

  const refreshState = () => {
    wsClient.send('command', 'volume.requestState', {});
    wsClient.send('command', 'media.requestNowPlaying', {});
    if ('vibrate' in navigator) {
      navigator.vibrate(15);
    }
  };

  return (
    <div className="w-full space-y-4 select-none animate-fadeIn pb-16">
      {/* 1. Header with Refresh */}
      <div className="flex items-center justify-between">
        <div>
          <div className="flex items-center gap-2">
            <h2 className="text-lg font-bold text-white flex items-center gap-2">
              <Music className="w-5 h-5 text-brand-400" />
              {t('media.title')}
            </h2>
            <span className="px-1.5 py-0.5 text-[10px] font-bold bg-brand-500/20 text-brand-400 rounded-md border border-brand-500/30">
              v2.0
            </span>
          </div>
          <p className="text-xs text-slate-400">{t('media.subtitle')}</p>
        </div>
        <button
          onClick={refreshState}
          title={t('media.refresh')}
          aria-label={t('media.refresh')}
          className="p-2 rounded-xl bg-dark-800 hover:bg-dark-700 text-slate-400 hover:text-white border border-slate-700 active:scale-95 transition-all"
        >
          <RefreshCw className="w-4 h-4" />
        </button>
      </div>

      {/* 2. Now Playing Glassmorphic Card */}
      <div className="relative shrink-0 overflow-hidden rounded-3xl bg-gradient-to-br from-slate-900/90 via-slate-800/80 to-dark-900/90 border border-slate-700/60 p-5 shadow-2xl backdrop-blur-xl">
        <div className="flex items-center gap-4">
          {/* Album Art / Icon */}
          <div className="w-16 h-16 rounded-2xl bg-gradient-to-tr from-brand-600 to-indigo-600 flex items-center justify-center shadow-lg shadow-brand-500/20 flex-shrink-0">
            <Music className="w-8 h-8 text-white animate-pulse" />
          </div>

          {/* Track Info */}
          <div className="flex-1 min-w-0">
            <div className="text-[10px] uppercase font-bold tracking-wider text-brand-400 mb-0.5 truncate">
              {nowPlaying?.sourceApp ? nowPlaying.sourceApp : t('media.defaultSource')}
            </div>
            <h3 className="text-base font-bold text-white truncate leading-tight">
              {nowPlaying?.title || t('media.noMedia')}
            </h3>
            <p className="text-xs text-slate-400 truncate mt-0.5">
              {nowPlaying?.artist || (nowPlaying?.title ? t('media.unknownArtist') : t('media.noMediaHint'))}
            </p>
          </div>
        </div>

        {/* Playback Controls */}
        <div className="flex items-center justify-around gap-2 mt-5 pt-3 border-t border-slate-700/40">
          {/* Previous Track Button */}
          <button
            onClick={() => {
              if ('vibrate' in navigator) navigator.vibrate(10);
              executeMediaAction('previous');
            }}
            className="flex-1 max-w-[84px] h-16 rounded-2xl bg-slate-800 hover:bg-slate-700 active:bg-slate-600 active:scale-95 text-slate-100 flex flex-col items-center justify-center gap-1 border-2 border-slate-600/80 shadow-md transition-all select-none"
            title={t('media.prev')}
            aria-label={t('media.prev')}
          >
            <SkipBack className="w-6 h-6 text-brand-300" />
            <span className="text-[11px] font-bold tracking-wide">{t('media.prev')}</span>
          </button>

          {/* Play / Pause Main Hero Button */}
          <button
            onClick={() => {
              if ('vibrate' in navigator) navigator.vibrate(15);
              executeMediaAction('playPause');
            }}
            className="flex-1 max-w-[110px] h-16 rounded-2xl bg-gradient-to-r from-brand-500 via-indigo-500 to-brand-600 hover:brightness-110 active:scale-95 text-white flex flex-col items-center justify-center gap-1 border-2 border-brand-300/40 shadow-xl shadow-brand-500/30 transition-all select-none"
            title={nowPlaying?.isPlaying ? t('media.pause') : t('media.play')}
            aria-label={nowPlaying?.isPlaying ? t('media.pause') : t('media.play')}
          >
            {nowPlaying?.isPlaying ? (
              <>
                <Pause className="w-7 h-7 fill-current" />
                <span className="text-[11px] font-extrabold uppercase tracking-wider">{t('media.pause')}</span>
              </>
            ) : (
              <>
                <Play className="w-7 h-7 fill-current ml-0.5" />
                <span className="text-[11px] font-extrabold uppercase tracking-wider">{t('media.play')}</span>
              </>
            )}
          </button>

          {/* Next Track Button */}
          <button
            onClick={() => {
              if ('vibrate' in navigator) navigator.vibrate(10);
              executeMediaAction('next');
            }}
            className="flex-1 max-w-[84px] h-16 rounded-2xl bg-slate-800 hover:bg-slate-700 active:bg-slate-600 active:scale-95 text-slate-100 flex flex-col items-center justify-center gap-1 border-2 border-slate-600/80 shadow-md transition-all select-none"
            title={t('media.next')}
            aria-label={t('media.next')}
          >
            <SkipForward className="w-6 h-6 text-brand-300" />
            <span className="text-[11px] font-bold tracking-wide">{t('media.next')}</span>
          </button>

          {/* Stop Button */}
          <button
            onClick={() => {
              if ('vibrate' in navigator) navigator.vibrate(10);
              executeMediaAction('stop');
            }}
            className="w-14 h-16 rounded-2xl bg-slate-900/90 hover:bg-slate-800 active:bg-rose-950/40 active:scale-95 text-slate-400 hover:text-rose-400 flex flex-col items-center justify-center gap-1 border border-slate-700/80 transition-all select-none"
            title={t('media.stop')}
            aria-label={t('media.stop')}
          >
            <Square className="w-5 h-5" />
            <span className="text-[10px] font-medium">{t('media.stop')}</span>
          </button>
        </div>
      </div>

      {/* 3. Customizable Stream Deck Grid */}
      <StreamDeckGrid />

      {/* 3b. Live Two-Way Audio (PC ↔ iPhone) */}
      <div className="shrink-0 bg-dark-800/80 rounded-3xl p-4 border border-slate-700/60 shadow-xl space-y-3">
        <div className="flex items-center justify-between gap-2">
          <div className="flex items-center gap-2 text-xs font-bold text-slate-200 uppercase tracking-wider">
            <Headphones className="w-4 h-4 text-cyan-400" />
            <span>{t('audio.cardTitle')}</span>
          </div>
          {audioOutActive && (
            <span className="text-[10px] font-mono text-emerald-400">
              {audioOutMode === 'webrtc' ? t('audio.listeningWebRtc') : t('audio.listeningPcm')}
            </span>
          )}
        </div>

        <div className="grid grid-cols-2 gap-2">
          <button
            type="button"
            onClick={() => {
              if ('vibrate' in navigator) navigator.vibrate(10);
              if (audioOutActive) webrtcClient.stopAudioOut();
              else webrtcClient.startAudioOut();
            }}
            className={`py-2.5 px-3 rounded-2xl text-xs font-semibold border flex items-center justify-center gap-1.5 transition-all active:scale-95 ${
              audioOutActive
                ? 'bg-emerald-500 text-white border-emerald-400 shadow-md shadow-emerald-500/25'
                : 'bg-dark-900 text-slate-200 border-slate-700 hover:bg-slate-800'
            }`}
          >
            {audioOutActive ? <Volume2 className="w-4 h-4" /> : <VolumeX className="w-4 h-4 text-slate-400" />}
            <span className="truncate">{audioOutActive ? t('audio.stopListen') : t('audio.listenPc')}</span>
          </button>

          <button
            type="button"
            disabled={webrtcCaps !== null && !webrtcCaps.micInSupported && !micInActive}
            onClick={() => {
              if ('vibrate' in navigator) navigator.vibrate(10);
              if (micInActive) webrtcClient.stopMicIn();
              else webrtcClient.startMicIn();
            }}
            className={`py-2.5 px-3 rounded-2xl text-xs font-semibold border flex items-center justify-center gap-1.5 transition-all active:scale-95 disabled:opacity-45 ${
              micInActive
                ? 'bg-rose-500 text-white border-rose-400 shadow-md shadow-rose-500/25 animate-pulse'
                : 'bg-dark-900 text-slate-200 border-slate-700 hover:bg-slate-800'
            }`}
          >
            {micInActive ? <Mic className="w-4 h-4" /> : <MicOff className="w-4 h-4 text-slate-400" />}
            <span className="truncate">{micInActive ? t('audio.micActive') : t('audio.micBtn')}</span>
          </button>
        </div>

        {webrtcCaps && !webrtcCaps.micInSupported && (
          <div className="flex items-start gap-1.5 text-[10px] text-slate-400 bg-dark-900/70 rounded-xl px-2.5 py-2 border border-slate-700/60">
            <Info className="w-3.5 h-3.5 text-cyan-400 shrink-0 mt-0.5" />
            <span>{t('audio.vbCableHint')}</span>
          </div>
        )}

        {audioError === 'secure_context' && (
          <div className="flex items-start gap-1.5 text-[10px] text-amber-300 bg-amber-500/10 rounded-xl px-2.5 py-2 border border-amber-500/30">
            <Info className="w-3.5 h-3.5 shrink-0 mt-0.5" />
            <span>{t('audio.secureContextHint')}</span>
          </div>
        )}
      </div>

      {/* 4. Master Volume Card */}
      <div className="shrink-0 bg-dark-800/80 rounded-3xl p-5 border border-slate-700/60 shadow-xl space-y-4">
        <div className="flex items-center justify-between">
          <div className="flex items-center gap-2.5">
            <button
              onClick={toggleMasterMute}
              className={`p-2.5 rounded-2xl border transition-all ${
                isMuted
                  ? 'bg-rose-500/20 text-rose-400 border-rose-500/40'
                  : 'bg-brand-500/20 text-brand-300 border-brand-500/40'
              }`}
              title={isMuted ? 'Unmute Master' : 'Mute Master'}
              aria-label={isMuted ? 'Unmute Master' : 'Mute Master'}
            >
              {isMuted ? <VolumeX className="w-5 h-5" /> : masterVol < 30 ? <Volume1 className="w-5 h-5" /> : <Volume2 className="w-5 h-5" />}
            </button>
            <div>
              <div className="text-xs font-semibold text-slate-400">{t('media.masterVolume')}</div>
              <div className="text-lg font-bold text-white font-mono">
                {isMuted ? t('media.muted') : `${Math.round(masterVol)}%`}
              </div>
            </div>
          </div>

          {/* Quick Presets */}
          <div className="flex items-center gap-1.5">
            {[0, 25, 50, 75, 100].map((preset) => (
              <button
                key={preset}
                onClick={() => handlePresetClick(preset)}
                className={`px-2 py-1 rounded-xl text-[10px] font-bold border transition-colors ${
                  !isMuted && Math.round(masterVol) === preset
                    ? 'bg-brand-500 text-white border-brand-400'
                    : 'bg-dark-900 text-slate-400 border-slate-700 hover:text-white'
                }`}
              >
                {preset === 0 ? t('media.mutePreset') : `${preset}%`}
              </button>
            ))}
          </div>
        </div>

        {/* Master Slider with +/- 5% micro-step buttons */}
        <div className="flex items-center gap-2.5">
          <button
            onClick={() => {
              const next = Math.max(0, masterVol - 5);
              setMasterVolume(next);
              if ('vibrate' in navigator) navigator.vibrate(6);
            }}
            className="px-2.5 py-1.5 rounded-xl bg-dark-900 hover:bg-dark-700 text-slate-300 font-bold text-xs border border-slate-700 active:scale-95 transition-all shrink-0"
            title="Decrease volume by 5%"
            aria-label="Volume minus 5%"
          >
            -5%
          </button>
          <input
            type="range"
            min="0"
            max="100"
            step="1"
            value={isMuted ? 0 : masterVol}
            onChange={handleMasterChange}
            aria-label="Master volume slider"
            className="flex-1 h-3 bg-dark-900 rounded-lg appearance-none cursor-pointer accent-brand-500"
          />
          <button
            onClick={() => {
              const next = Math.min(100, masterVol + 5);
              setMasterVolume(next);
              if ('vibrate' in navigator) navigator.vibrate(6);
            }}
            className="px-2.5 py-1.5 rounded-xl bg-dark-900 hover:bg-dark-700 text-slate-300 font-bold text-xs border border-slate-700 active:scale-95 transition-all shrink-0"
            title="Increase volume by 5%"
            aria-label="Volume plus 5%"
          >
            +5%
          </button>
        </div>
      </div>

      {/* 4. Windows Volume Mixer (App Sessions) */}
      <div className="shrink-0 bg-dark-800/80 rounded-3xl p-5 border border-slate-700/60 shadow-xl space-y-3.5">
        <div className="flex items-center justify-between">
          <div className="flex items-center gap-2 text-xs font-bold text-slate-300 uppercase tracking-wider">
            <Sliders className="w-4 h-4 text-emerald-400" />
            {t('media.mixerTitle')}
          </div>
          <span className="text-[10px] text-slate-500 font-mono">
            {t('media.activeApps', { count: sessions.length })}
          </span>
        </div>

        {sessions.length === 0 ? (
          <div className="py-6 text-center text-xs text-slate-500">
            {t('media.noApps')}
          </div>
        ) : (
          <div className="space-y-3">
            {sessions.map((session) => (
              <div
                key={session.id}
                className="bg-dark-900/80 rounded-2xl p-3 border border-slate-700/50 space-y-2"
              >
                <div className="flex items-center justify-between">
                  <div className="flex items-center gap-2 min-w-0">
                    <AppWindow className="w-4 h-4 text-slate-400 flex-shrink-0" />
                    <span className="text-xs font-semibold text-slate-200 truncate">
                      {session.name}
                    </span>
                  </div>

                  <div className="flex items-center gap-2">
                    <span className="text-[11px] font-mono text-slate-400">
                      {session.isMuted ? t('media.mutePreset') : `${Math.round(session.volume)}%`}
                    </span>
                    <button
                      onClick={() => toggleSessionMute(session.id)}
                      className={`p-1.5 rounded-lg border text-xs transition-colors ${
                        session.isMuted
                          ? 'bg-rose-500/20 text-rose-400 border-rose-500/40'
                          : 'bg-dark-800 text-slate-400 border-slate-700 hover:text-white'
                      }`}
                    >
                      {session.isMuted ? <VolumeX className="w-3.5 h-3.5" /> : <Volume2 className="w-3.5 h-3.5" />}
                    </button>
                  </div>
                </div>

                <input
                  type="range"
                  min="0"
                  max="100"
                  step="1"
                  value={session.isMuted ? 0 : session.volume}
                  onChange={(e) => {
                    const val = parseFloat(e.target.value);
                    setSessionVolume(session.id, val);
                  }}
                  className="w-full h-2 bg-dark-800 rounded-lg appearance-none cursor-pointer accent-emerald-500"
                />
              </div>
            ))}
          </div>
        )}
      </div>
    </div>
  );
};
