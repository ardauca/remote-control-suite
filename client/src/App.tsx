import React, { useCallback, useEffect, useState } from 'react';
import { wsClient } from './protocol/wsClient';
import { useConnectionStore } from './stores/connectionStore';
import { useTranslation } from './i18n/useTranslation';
import { ConnectionStatusCard } from './features/status/ConnectionStatusCard';
import { PairingModal } from './features/status/PairingModal';
import { FeatureAccessGate } from './features/status/FeatureAccessGate';
import { NavigationBar, TabType } from './features/navigation/NavigationBar';
import { TouchpadView } from './features/touchpad/TouchpadView';
import { KeyboardControlBar } from './features/keyboard/KeyboardControlBar';
import { ScreenView } from './features/screen/ScreenView';
import { MediaControlView } from './features/media/MediaControlView';
import { PowerSystemView } from './features/power/PowerSystemView';
import { FileTransferView } from './features/files/FileTransferView';
import { WindowSwitcherView } from './features/windows/WindowSwitcherView';
import { SystemMonitorView } from './features/telemetry/SystemMonitorView';
import {
  Smartphone,
  ShieldCheck,
  ShieldAlert,
  FolderOpen,
  AppWindow,
  Cpu,
  Power
} from 'lucide-react';

type ToolsSubTab = 'files' | 'windows' | 'system' | 'power';

export const App: React.FC = () => {
  const { t, language, toggleLanguage } = useTranslation();
  const [activeTab, setActiveTab] = useState<TabType>('remote');
  const [toolsSubTab, setToolsSubTab] = useState<ToolsSubTab>('files');
  const [isPairingOpen, setIsPairingOpen] = useState(false);
  const [autoFocusKeyboard, setAutoFocusKeyboard] = useState(false);
  const [keyboardOpenedFromScreen, setKeyboardOpenedFromScreen] = useState(false);
  const {
    status,
    isAuthenticating,
    isAuthenticated,
    latency,
    reconnectAttempts,
    profileFallbackUsed,
    activeProfile,
    localUrl,
    remoteUrl,
    pendingPairPin,
    switchProfile,
    fetchHealthInfo,
    addLog
  } = useConnectionStore();

  const openKeyboardForTyping = useCallback(() => {
    setAutoFocusKeyboard(true);
    setKeyboardOpenedFromScreen(true);
    setActiveTab('keyboard');
  }, []);

  const handleTabChange = useCallback((tab: TabType) => {
    if (tab === 'keyboard') {
      setAutoFocusKeyboard(true);
      setKeyboardOpenedFromScreen(false);
    } else {
      setKeyboardOpenedFromScreen(false);
    }
    setActiveTab(tab);
  }, []);

  useEffect(() => {
    // Discover Tailscale remote URL, WoL MAC address, and default language from /api/health
    fetchHealthInfo();
    // Attempt auto-connect on startup
    wsClient.connect();
  }, [fetchHealthInfo]);

  useEffect(() => {
    if (status === 'connected') {
      fetchHealthInfo();
    }
  }, [status, fetchHealthInfo]);

  // Dual-profile auto-fallback: after 2 consecutive reconnect failures, try alternate profile once
  useEffect(() => {
    if (status === 'reconnecting' && reconnectAttempts >= 2 && !profileFallbackUsed) {
      const alternateProfile = activeProfile === 'local' ? 'remote' : 'local';
      const hasAlternate = alternateProfile === 'remote' ? Boolean(remoteUrl) : Boolean(localUrl);
      if (hasAlternate) {
        switchProfile(alternateProfile, { markFallback: true });
        addLog(
          'info',
          t('conn.autoFallbackLog', {
            profile: alternateProfile === 'remote' ? t('conn.profileRemote') : t('conn.profileLocal')
          })
        );
        wsClient.reconnectImmediate();
      }
    }
  }, [status, reconnectAttempts, profileFallbackUsed, activeProfile, remoteUrl, localUrl, switchProfile, addLog, t]);

  useEffect(() => {
    if (status === 'connected' && !isAuthenticated && !isAuthenticating) {
      setIsPairingOpen(true);
    } else if (isAuthenticated || isAuthenticating) {
      setIsPairingOpen(false);
    }
  }, [status, isAuthenticated, isAuthenticating, pendingPairPin]);

  // Screen Wake Lock: Keep phone screen awake while connected to prevent auto-lock during remote control
  useEffect(() => {
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    let wakeLockSentinel: any = null;

    const requestWakeLock = async () => {
      if ('wakeLock' in navigator && status === 'connected' && document.visibilityState === 'visible') {
        try {
          // eslint-disable-next-line @typescript-eslint/no-explicit-any
          wakeLockSentinel = await (navigator as any).wakeLock.request('screen');
        } catch {
          // Ignore - e.g. low power mode or battery saver
        }
      }
    };

    const releaseWakeLock = () => {
      if (wakeLockSentinel) {
        wakeLockSentinel.release().catch(() => {});
        wakeLockSentinel = null;
      }
    };

    if (status === 'connected') {
      requestWakeLock();
    } else {
      releaseWakeLock();
    }

    const handleVisibilityChange = () => {
      if (document.visibilityState === 'visible' && status === 'connected') {
        requestWakeLock();
      } else {
        releaseWakeLock();
      }
    };

    document.addEventListener('visibilitychange', handleVisibilityChange);

    return () => {
      document.removeEventListener('visibilitychange', handleVisibilityChange);
      releaseWakeLock();
    };
  }, [status]);

  return (
    <div className="flex flex-col h-full w-full bg-dark-900 text-slate-100 select-none overflow-hidden">
      {/* Top Header with iOS Safe Area */}
      <header className="shrink-0 bg-dark-900/95 backdrop-blur-2xl border-b border-slate-800/80 px-3 pt-3 pb-2.5 safe-top z-30">
        <div className="flex items-center justify-between max-w-md mx-auto gap-2">
          <div className="flex items-center gap-2 min-w-0">
            <div className="w-8 h-8 rounded-xl bg-gradient-to-tr from-brand-600 via-indigo-500 to-cyan-400 flex items-center justify-center shadow-lg shadow-brand-500/20 shrink-0">
              <Smartphone className="w-4 h-4 text-white" />
            </div>
            <div className="min-w-0">
              <h1 className="text-sm font-bold text-white tracking-tight flex items-center gap-1.5 leading-none truncate">
                Remote Suite
                <span className="text-[9px] font-mono text-slate-400 bg-slate-800/80 px-1 py-0.5 rounded border border-slate-700/60">v2.0</span>
              </h1>
              <p className="text-[10px] text-slate-400 font-medium mt-0.5 truncate">{t('app.subtitle')}</p>
            </div>
          </div>

          <div className="flex items-center gap-1.5 shrink-0">
            {/* Compact TR / EN Language Toggle */}
            <button
              type="button"
              onClick={() => {
                if ('vibrate' in navigator) navigator.vibrate(6);
                toggleLanguage();
              }}
              aria-label="Language / Dil"
              title="TR / EN"
              className="px-2 py-1 rounded-full text-[10px] font-mono font-bold bg-dark-800 hover:bg-slate-700 text-slate-300 border border-slate-700/80 transition-colors active:scale-95"
            >
              {language.toUpperCase()}
            </button>

            {status === 'connected' && (
              <span className={`inline-flex items-center gap-1 px-2 py-0.5 rounded-full text-[10px] font-semibold border ${
                isAuthenticated
                  ? 'bg-emerald-500/10 text-emerald-400 border-emerald-500/20'
                  : 'bg-amber-500/10 text-amber-400 border-amber-500/20'
              }`}>
                {isAuthenticated ? <ShieldCheck className="w-3 h-3" /> : <ShieldAlert className="w-3 h-3" />}
                <span className="hidden sm:inline whitespace-nowrap">{isAuthenticated ? t('app.paired') : t('app.unpaired')}</span>
              </span>
            )}

            {/* Real-time Connection Quality & Instant Reconnect Pill */}
            <button
              type="button"
              onClick={() => {
                if (status === 'disconnected') {
                  if ('vibrate' in navigator) navigator.vibrate(10);
                  wsClient.connect();
                }
              }}
              disabled={status === 'connecting' || status === 'reconnecting'}
              aria-label={`${status}${latency !== null ? `, ${latency}ms` : ''}`}
              className={`inline-flex items-center gap-1.5 px-2.5 py-1 rounded-full text-[10px] font-mono font-semibold border transition-all active:scale-95 ${
                status === 'connected'
                  ? latency !== null && latency > 90
                    ? 'bg-amber-500/10 text-amber-300 border-amber-500/30'
                    : 'bg-emerald-500/10 text-emerald-300 border-emerald-500/30'
                  : status === 'connecting' || status === 'reconnecting'
                  ? 'bg-amber-500/10 text-amber-400 border-amber-500/30 animate-pulse'
                  : 'bg-rose-500/15 text-rose-300 border-rose-500/40 hover:bg-rose-500/25 cursor-pointer shadow-sm shadow-rose-950/40'
              }`}
            >
              <span className={`w-2 h-2 rounded-full ${
                status === 'connected'
                  ? latency !== null && latency > 90
                    ? 'bg-amber-400 shadow-sm shadow-amber-400/50'
                    : 'bg-emerald-400 shadow-sm shadow-emerald-400/60 animate-pulse'
                  : status === 'connecting' || status === 'reconnecting'
                  ? 'bg-amber-400 animate-ping'
                  : 'bg-rose-500'
              }`} />
              <span>
                {status === 'connected'
                  ? latency !== null ? `${latency} ms` : t('app.connected')
                  : status === 'reconnecting'
                  ? t('app.reconnecting')
                  : status === 'connecting'
                  ? t('app.connecting')
                  : t('app.reconnect')}
              </span>
            </button>
          </div>
        </div>
      </header>

      {/* Pairing Modal (Active when connected and unauthenticated) */}
      <PairingModal
        isOpen={isPairingOpen}
        onClose={() => setIsPairingOpen(false)}
      />

      {/* Main View Area */}
      <main className={`flex-1 ${
        activeTab === 'remote'
          ? 'overflow-hidden p-2 flex flex-col touch-none'
          : activeTab === 'screen'
          ? 'overflow-y-auto px-3 py-3 space-y-3'
          : 'overflow-y-auto px-4 py-4 space-y-4'
      }`}>
        {activeTab === 'more' && (
          <div className="max-w-md mx-auto space-y-4">
            {/* Tools Sub-Tabs: Dosyalar | Pencereler | Sistem | Güç & Bağlantı */}
            <div className="grid grid-cols-4 gap-1 bg-dark-800/90 p-1 rounded-2xl border border-slate-700/70">
              {([
                { id: 'files', label: t('tools.files'), icon: FolderOpen },
                { id: 'windows', label: t('tools.windows'), icon: AppWindow },
                { id: 'system', label: t('tools.system'), icon: Cpu },
                { id: 'power', label: t('tools.power'), icon: Power }
              ] as const).map((sub) => {
                const Icon = sub.icon;
                const active = toolsSubTab === sub.id;
                return (
                  <button
                    key={sub.id}
                    type="button"
                    onClick={() => {
                      if ('vibrate' in navigator) navigator.vibrate(6);
                      setToolsSubTab(sub.id);
                    }}
                    className={`py-2 px-1 rounded-xl flex flex-col items-center justify-center gap-0.5 text-[10px] font-semibold transition-all active:scale-95 ${
                      active
                        ? 'bg-brand-500 text-white shadow-md shadow-brand-500/25'
                        : 'text-slate-400 hover:text-slate-200'
                    }`}
                  >
                    <Icon className="w-4 h-4" />
                    <span className="truncate max-w-full leading-tight">{sub.label}</span>
                  </button>
                );
              })}
            </div>

            {toolsSubTab === 'power' ? (
              <div className="space-y-4">
                <FeatureAccessGate onPair={() => setIsPairingOpen(true)}>
                  <PowerSystemView />
                </FeatureAccessGate>

                <ConnectionStatusCard onPair={() => setIsPairingOpen(true)} />
              </div>
            ) : (status !== 'connected' || !isAuthenticated) ? (
              <div className="space-y-4">
                <FeatureAccessGate onPair={() => setIsPairingOpen(true)}>
                  <div />
                </FeatureAccessGate>
                <ConnectionStatusCard onPair={() => setIsPairingOpen(true)} />
              </div>
            ) : (
              <>
                {toolsSubTab === 'files' && <FileTransferView />}
                {toolsSubTab === 'windows' && <WindowSwitcherView />}
                {toolsSubTab === 'system' && <SystemMonitorView />}
              </>
            )}
          </div>
        )}

        {activeTab === 'remote' && (
          <FeatureAccessGate onPair={() => setIsPairingOpen(true)}>
            <TouchpadView />
          </FeatureAccessGate>
        )}

        {activeTab === 'keyboard' && (
          <FeatureAccessGate onPair={() => setIsPairingOpen(true)}>
            <div className="mx-auto w-full max-w-md space-y-3 pb-16">
              <div className="px-1">
                <h2 className="text-lg font-bold text-white">{t('app.keyboardTitle')}</h2>
                <p className="mt-1 text-xs text-slate-400">
                  {keyboardOpenedFromScreen
                    ? t('app.keyboardHintFromScreen')
                    : t('app.keyboardHintDefault')}
                </p>
              </div>
              <KeyboardControlBar
                autoFocusInput={autoFocusKeyboard}
                onAutoFocusHandled={() => setAutoFocusKeyboard(false)}
              />
            </div>
          </FeatureAccessGate>
        )}

        {activeTab === 'screen' && (
          <FeatureAccessGate onPair={() => setIsPairingOpen(true)}>
            <ScreenView onTextInputFocus={openKeyboardForTyping} />
          </FeatureAccessGate>
        )}

        {activeTab === 'media' && (
          <FeatureAccessGate onPair={() => setIsPairingOpen(true)}>
            <MediaControlView />
          </FeatureAccessGate>
        )}

      </main>

      {/* Bottom Mobile Navigation */}
      <NavigationBar activeTab={activeTab} onTabChange={handleTabChange} />
    </div>
  );
};

export default App;
