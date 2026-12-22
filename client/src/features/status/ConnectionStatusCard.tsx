import React, { useEffect, useState } from 'react';
import { getDefaultServerUrl, useConnectionStore } from '../../stores/connectionStore';
import { wsClient } from '../../protocol/wsClient';
import { useTranslation } from '../../i18n/useTranslation';
import {
  Wifi,
  WifiOff,
  Activity,
  Server,
  RefreshCw,
  ShieldCheck,
  Clipboard,
  Check,
  Home,
  Globe,
  Power,
  ShieldOff
} from 'lucide-react';

interface ConnectionStatusCardProps {
  onPair: () => void;
}

async function copyTextSafe(text: string): Promise<boolean> {
  try {
    if (navigator.clipboard?.writeText) {
      await navigator.clipboard.writeText(text);
      return true;
    }
    const temporaryInput = document.createElement('textarea');
    temporaryInput.value = text;
    temporaryInput.readOnly = true;
    temporaryInput.style.position = 'fixed';
    temporaryInput.style.opacity = '0';
    temporaryInput.style.fontSize = '16px';
    document.body.appendChild(temporaryInput);
    temporaryInput.focus();
    temporaryInput.select();
    temporaryInput.setSelectionRange(0, temporaryInput.value.length);
    const copied = document.execCommand('copy');
    temporaryInput.remove();
    return copied;
  } catch {
    return false;
  }
}

export const ConnectionStatusCard: React.FC<ConnectionStatusCardProps> = ({ onPair }) => {
  const { t } = useTranslation();
  const {
    status,
    serverUrl,
    localUrl,
    remoteUrl,
    activeProfile,
    macAddress,
    latency,
    serverInfo,
    reconnectAttempts,
    logs,
    isAuthenticated,
    deviceName,
    setLocalUrl,
    setRemoteUrl,
    switchProfile,
    resetServerUrl,
    revokeAllSessions
  } = useConnectionStore();

  const [inputLocalUrl, setInputLocalUrl] = useState(localUrl);
  const [inputRemoteUrl, setInputRemoteUrl] = useState(remoteUrl);
  const [showSettings, setShowSettings] = useState(false);
  const [diagnosticsCopied, setDiagnosticsCopied] = useState(false);
  const [macCopied, setMacCopied] = useState(false);
  const [confirmRevokeAll, setConfirmRevokeAll] = useState(false);

  useEffect(() => {
    setInputLocalUrl(localUrl);
  }, [localUrl]);

  useEffect(() => {
    setInputRemoteUrl(remoteUrl);
  }, [remoteUrl]);

  useEffect(() => {
    if (!confirmRevokeAll) return;
    const timer = window.setTimeout(() => setConfirmRevokeAll(false), 5000);
    return () => window.clearTimeout(timer);
  }, [confirmRevokeAll]);

  const copyDiagnostics = async () => {
    const pointer = wsClient.getPointerDiagnostics();
    const diagnostics = [
      'Remote Suite connection diagnostics',
      'Client version: 2.0',
      `Time: ${new Date().toISOString()}`,
      `Status: ${status}`,
      `Profile: ${activeProfile}`,
      `Authorized: ${isAuthenticated ? `Yes (${deviceName || 'Paired Device'})` : 'No'}`,
      `Server: ${serverInfo?.serverName || 'Unknown'} (${serverInfo?.os || 'Unknown OS'})`,
      `Active WebSocket: ${serverUrl}`,
      `Local URL: ${localUrl || 'None'}`,
      `Remote URL: ${remoteUrl || 'None'}`,
      `MAC: ${macAddress || 'Unknown'}`,
      `Latency: ${latency === null ? 'Unavailable' : `${latency} ms`}`,
      `Reconnect attempts: ${reconnectAttempts}`,
      `Touchpad mouse.move: ${pointer.attempted} attempted, ${pointer.sent} sent, ${pointer.blocked} blocked, ${pointer.errors} send errors`,
      `Last pointer delta: ${pointer.lastDelta ? `${pointer.lastDelta.dx}, ${pointer.lastDelta.dy}` : 'None'}`,
      `Last pointer send: ${pointer.lastSentAt ? new Date(pointer.lastSentAt).toISOString() : 'None'}`,
      `Windows mouse input: ${pointer.windowsAccepted} accepted, ${pointer.windowsRejected} rejected`,
      `Last Windows mouse ack: ${pointer.lastWindowsAck ? `${pointer.lastWindowsAck.accepted ? 'accepted' : 'REJECTED'} (${pointer.lastWindowsAck.dx}, ${pointer.lastWindowsAck.dy}) at ${new Date(pointer.lastWindowsAck.at).toISOString()}` : 'None'}`,
      '',
      'Recent events:',
      ...(logs.length > 0
        ? logs.slice(0, 30).map((log) => `${log.time} [${log.level.toUpperCase()}] ${log.message}`)
        : ['No connection events recorded'])
    ].join('\n');

    const ok = await copyTextSafe(diagnostics);
    if (ok) {
      setDiagnosticsCopied(true);
      window.setTimeout(() => setDiagnosticsCopied(false), 2500);
    } else {
      setDiagnosticsCopied(false);
      useConnectionStore.getState().addLog('warn', t('conn.diagnosticsWarn'));
    }
  };

  const handleCopyMac = async () => {
    if (!macAddress) return;
    const ok = await copyTextSafe(macAddress);
    if (ok) {
      if ('vibrate' in navigator) navigator.vibrate(8);
      setMacCopied(true);
      window.setTimeout(() => setMacCopied(false), 2500);
    }
  };

  const handleProfileSwitch = (profile: 'local' | 'remote') => {
    if (profile === 'remote' && !remoteUrl) {
      setShowSettings(true);
      return;
    }
    if ('vibrate' in navigator) navigator.vibrate(8);
    const targetWs = switchProfile(profile);
    wsClient.disconnect();
    wsClient.connect(targetWs);
  };

  const handleSaveUrls = (e: React.FormEvent) => {
    e.preventDefault();
    setLocalUrl(inputLocalUrl);
    setRemoteUrl(inputRemoteUrl);
    const nextWs = useConnectionStore.getState().serverUrl;
    wsClient.disconnect();
    wsClient.connect(nextWs);
  };

  const handleRevokeAll = () => {
    if (!confirmRevokeAll) {
      if ('vibrate' in navigator) navigator.vibrate(10);
      setConfirmRevokeAll(true);
      return;
    }
    if ('vibrate' in navigator) navigator.vibrate(20);
    setConfirmRevokeAll(false);
    revokeAllSessions();
  };

  const getStatusBadge = () => {
    switch (status) {
      case 'connected':
        return (
          <span className="inline-flex items-center gap-1.5 px-2.5 py-1 rounded-full text-xs font-semibold bg-emerald-500/10 text-emerald-400 border border-emerald-500/20 shrink-0 whitespace-nowrap">
            <span className="w-2 h-2 rounded-full bg-emerald-400 animate-pulse"></span>
            {t('conn.statusConnected')}
          </span>
        );
      case 'connecting':
        return (
          <span className="inline-flex items-center gap-1.5 px-2.5 py-1 rounded-full text-xs font-semibold bg-amber-500/10 text-amber-400 border border-amber-500/20 shrink-0 whitespace-nowrap">
            <RefreshCw className="w-3 h-3 animate-spin" />
            {t('conn.statusConnecting')}
          </span>
        );
      case 'reconnecting':
        return (
          <span className="inline-flex items-center gap-1.5 px-2.5 py-1 rounded-full text-xs font-semibold bg-orange-500/10 text-orange-400 border border-orange-500/20 shrink-0 whitespace-nowrap">
            <RefreshCw className="w-3 h-3 animate-spin" />
            {t('conn.statusReconnecting', { count: reconnectAttempts })}
          </span>
        );
      case 'disconnected':
      default:
        return (
          <span className="inline-flex items-center gap-1.5 px-2.5 py-1 rounded-full text-xs font-semibold bg-rose-500/10 text-rose-400 border border-rose-500/20 shrink-0 whitespace-nowrap">
            <WifiOff className="w-3 h-3" />
            {t('conn.statusDisconnected')}
          </span>
        );
    }
  };

  return (
    <div className="w-full max-w-md mx-auto space-y-4">
      {/* Primary Status Card */}
      <div className="bg-dark-800/80 backdrop-blur-md rounded-2xl p-5 border border-slate-800 shadow-xl space-y-4">
        <div className="flex items-center justify-between gap-2">
          <div className="flex items-center gap-2.5 min-w-0">
            <div className={`p-2.5 rounded-xl shrink-0 ${status === 'connected' ? 'bg-emerald-500/10 text-emerald-400' : 'bg-slate-800 text-slate-400'}`}>
              <Server className="w-5 h-5" />
            </div>
            <div className="min-w-0">
              <h2 className="text-base font-semibold text-white tracking-tight truncate">
                {serverInfo ? serverInfo.serverName : t('conn.hostFallback')}
              </h2>
              <p className="text-xs text-slate-400 truncate">
                {serverInfo ? serverInfo.os : t('conn.ready')}
              </p>
            </div>
          </div>
          {getStatusBadge()}
        </div>

        {/* Dual Connection Profiles: Ev (Yerel) / Uzaktan (Tailscale) */}
        <div className="space-y-1.5">
          <div className="text-[10px] font-semibold text-slate-400 uppercase tracking-wider">
            {t('conn.profileTitle')}
          </div>
          <div className="grid grid-cols-2 gap-2">
            <button
              type="button"
              onClick={() => handleProfileSwitch('local')}
              className={`py-2 px-2.5 rounded-xl text-xs font-semibold border flex flex-col items-center justify-center gap-0.5 transition-all active:scale-95 ${
                activeProfile === 'local'
                  ? 'bg-brand-500/20 text-brand-300 border-brand-500/50 shadow-sm shadow-brand-500/10'
                  : 'bg-dark-900/70 text-slate-400 border-slate-700/70 hover:text-slate-200'
              }`}
            >
              <span className="flex items-center gap-1.5 max-w-full">
                <Home className="w-3.5 h-3.5 shrink-0" />
                <span className="truncate">{t('conn.profileLocal')}</span>
              </span>
              <span className="text-[10px] font-normal opacity-75">LAN / .local</span>
            </button>

            <button
              type="button"
              onClick={() => handleProfileSwitch('remote')}
              className={`py-2 px-2.5 rounded-xl text-xs font-semibold border flex flex-col items-center justify-center gap-0.5 transition-all active:scale-95 ${
                activeProfile === 'remote'
                  ? 'bg-cyan-500/20 text-cyan-300 border-cyan-500/50 shadow-sm shadow-cyan-500/10'
                  : 'bg-dark-900/70 text-slate-400 border-slate-700/70 hover:text-slate-200'
              }`}
            >
              <span className="flex items-center gap-1.5 max-w-full">
                <Globe className="w-3.5 h-3.5 shrink-0" />
                <span className="truncate">{t('conn.profileRemote')}</span>
              </span>
              <span className="text-[10px] font-normal opacity-75">
                {remoteUrl ? 'HTTPS / VPN' : t('conn.profileRemoteNotSet')}
              </span>
            </button>
          </div>
        </div>

        {/* Real-time Metrics */}
        <div className="grid grid-cols-2 gap-3 pt-1">
          <div className="bg-dark-900/60 rounded-xl p-3 border border-slate-800/80">
            <div className="flex items-center justify-between text-xs text-slate-400 mb-1">
              <span>{t('conn.pingQuality')}</span>
              <Activity className="w-3.5 h-3.5 text-cyan-400" />
            </div>
            <div className="flex items-baseline justify-between">
              <div className="text-lg font-bold text-white tracking-tight">
                {status === 'connected' && latency !== null ? (
                  <span className={latency < 40 ? 'text-emerald-400' : latency < 100 ? 'text-amber-400' : 'text-rose-400'}>
                    {latency} ms
                  </span>
                ) : (
                  <span className="text-slate-500">--</span>
                )}
              </div>
              {status === 'connected' && latency !== null && (
                <span className={`text-[10px] font-semibold uppercase tracking-wider px-1.5 py-0.5 rounded ${
                  latency < 40
                    ? 'bg-emerald-500/15 text-emerald-400'
                    : latency < 100
                    ? 'bg-amber-500/15 text-amber-300'
                    : 'bg-rose-500/15 text-rose-300'
                }`}>
                  {latency < 40 ? t('conn.qualityGood') : latency < 100 ? t('conn.qualityFair') : t('conn.qualitySlow')}
                </span>
              )}
            </div>
            {status === 'connected' && (
              <button
                type="button"
                onClick={() => {
                  if ('vibrate' in navigator) navigator.vibrate(5);
                  wsClient.send('heartbeat', 'system.ping', { clientTime: Date.now() });
                }}
                className="mt-2 text-[10px] text-brand-400 hover:text-brand-300 flex items-center gap-1 font-medium transition-colors"
              >
                <RefreshCw className="w-2.5 h-2.5" />
                {t('conn.pingNow')}
              </button>
            )}
          </div>

          <div className="bg-dark-900/60 rounded-xl p-3 border border-slate-800/80 flex flex-col justify-between">
            <div>
              <div className="flex items-center justify-between text-xs text-slate-400 mb-1">
                <span>{t('conn.protocol')}</span>
                <ShieldCheck className="w-3.5 h-3.5 text-brand-500" />
              </div>
              <div className="text-sm font-bold text-white tracking-tight mt-1">
                <span>{activeProfile === 'remote' ? t('conn.protoRemote') : t('conn.protoLan')}</span>
              </div>
            </div>
            {status !== 'connected' && (
              <button
                type="button"
                onClick={() => {
                  if ('vibrate' in navigator) navigator.vibrate(10);
                  wsClient.connect(serverUrl);
                }}
                className="mt-2 text-[10px] text-emerald-400 hover:text-emerald-300 flex items-center gap-1 font-medium font-mono transition-colors"
              >
                <RefreshCw className="w-2.5 h-2.5 animate-spin" />
                {t('conn.connectNow')}
              </button>
            )}
          </div>
        </div>

        {/* Capabilities Pill List */}
        {serverInfo && serverInfo.capabilities && serverInfo.capabilities.length > 0 && (
          <div className="pt-2 border-t border-slate-800/60">
            <div className="text-[11px] font-medium text-slate-400 uppercase tracking-wider mb-2">
              {t('conn.capabilities')}
            </div>
            <div className="flex flex-wrap gap-1.5">
              {serverInfo.capabilities.map((cap) => (
                <span
                  key={cap}
                  className="px-2 py-0.5 rounded-md text-[11px] font-mono bg-dark-900 text-slate-300 border border-slate-700/60"
                >
                  {cap}
                </span>
              ))}
            </div>
          </div>
        )}

        {/* Security & Pairing Status Banner */}
        <div className="pt-2 border-t border-slate-800/60 space-y-2">
          <div className="flex items-center justify-between gap-2">
            <div className="flex items-center gap-2 min-w-0">
              <div className={`w-2 h-2 rounded-full shrink-0 ${isAuthenticated ? 'bg-emerald-400' : 'bg-amber-400'}`} />
              <span className="text-xs text-slate-300 truncate">
                {isAuthenticated
                  ? t('conn.authorized', { device: deviceName || t('conn.pairedDevice') })
                  : status === 'connected' ? t('conn.pairPrompt') : t('conn.pairAfterConnect')}
              </span>
            </div>
            {isAuthenticated ? (
              <button
                type="button"
                onClick={() => {
                  useConnectionStore.getState().clearAuth();
                  wsClient.disconnect();
                }}
                className="text-[11px] text-rose-400 hover:text-rose-300 underline shrink-0"
              >
                {t('conn.unpair')}
              </button>
            ) : status === 'connected' ? (
              <button
                type="button"
                onClick={onPair}
                className="rounded-lg bg-brand-500/15 px-2.5 py-1.5 text-[11px] font-semibold text-brand-300 transition-colors hover:bg-brand-500/25 shrink-0"
              >
                {t('conn.pairNow')}
              </button>
            ) : null}
          </div>

          {/* Revoke All Sessions (Authenticated) */}
          {isAuthenticated && (
            <button
              type="button"
              onClick={handleRevokeAll}
              className={`w-full py-2 px-3 rounded-xl text-[11px] font-semibold border flex items-center justify-center gap-1.5 transition-all active:scale-[0.98] ${
                confirmRevokeAll
                  ? 'bg-rose-600 text-white border-rose-400 shadow-md shadow-rose-600/30'
                  : 'bg-dark-900/70 text-rose-300/90 border-rose-500/30 hover:bg-rose-950/30'
              }`}
              title={t('conn.revokeAllDesc')}
            >
              <ShieldOff className="w-3.5 h-3.5" />
              <span>{confirmRevokeAll ? t('conn.revokeAllConfirm') : t('conn.revokeAll')}</span>
            </button>
          )}
        </div>

        {/* Quick Actions */}
        <div className="flex items-center gap-2 pt-1">
          {status === 'connected' ? (
            <button
              type="button"
              onClick={() => wsClient.disconnect()}
              className="flex-1 py-2.5 px-4 rounded-xl text-sm font-medium bg-rose-500/10 hover:bg-rose-500/20 text-rose-300 border border-rose-500/30 transition-colors"
            >
              {t('conn.disconnect')}
            </button>
          ) : (
            <button
              type="button"
              onClick={() => wsClient.connect(serverUrl)}
              className="flex-1 py-2.5 px-4 rounded-xl text-sm font-medium bg-brand-500 hover:bg-brand-600 text-white shadow-lg shadow-brand-500/25 transition-all active:scale-[0.98]"
            >
              {t('conn.connectNow')}
            </button>
          )}

          <button
            type="button"
            onClick={() => setShowSettings(!showSettings)}
            className="p-2.5 rounded-xl bg-dark-700 hover:bg-slate-700 text-slate-300 border border-slate-700 transition-colors"
            title={t('conn.configureUrl')}
            aria-label={t('conn.configureUrl')}
          >
            <Wifi className="w-5 h-5" />
          </button>
        </div>
      </div>

      {/* Host URL Configuration (Expandable) */}
      {showSettings && (
        <form onSubmit={handleSaveUrls} className="bg-dark-800 rounded-2xl p-4 border border-slate-800 space-y-3">
          <div className="text-xs font-semibold text-slate-200">{t('conn.hostUrlTitle')}</div>

          <div className="space-y-1">
            <label className="block text-[11px] text-slate-400">{t('conn.localUrlLabel')}</label>
            <input
              type="text"
              value={inputLocalUrl}
              onChange={(e) => setInputLocalUrl(e.target.value)}
              placeholder="ws://arda-pc.local:52520/ws"
              className="w-full px-3 py-2 text-xs bg-dark-900 text-white rounded-xl border border-slate-700 focus:outline-none focus:border-brand-500 font-mono"
            />
          </div>

          <div className="space-y-1">
            <label className="block text-[11px] text-slate-400">{t('conn.remoteUrlLabel')}</label>
            <input
              type="text"
              value={inputRemoteUrl}
              onChange={(e) => setInputRemoteUrl(e.target.value)}
              placeholder="https://arda-pc.example.ts.net"
              className="w-full px-3 py-2 text-xs bg-dark-900 text-white rounded-xl border border-slate-700 focus:outline-none focus:border-cyan-500 font-mono"
            />
          </div>

          <div className="flex gap-2">
            <button
              type="submit"
              className="flex-1 py-2 text-xs font-semibold bg-brand-500 hover:bg-brand-600 text-white rounded-xl"
            >
              {t('conn.saveTest')}
            </button>
            <button
              type="button"
              onClick={() => {
                const defaultUrl = getDefaultServerUrl();
                resetServerUrl();
                setInputLocalUrl(defaultUrl);
                wsClient.connect(defaultUrl);
              }}
              className="px-3 py-2 text-xs font-medium bg-slate-700 hover:bg-slate-600 text-slate-200 rounded-xl"
            >
              {t('common.reset')}
            </button>
          </div>
          <p className="text-[11px] text-slate-500">
            {t('conn.hostHint')}
          </p>
        </form>
      )}

      {/* Wake-on-LAN MAC Address Card */}
      {macAddress && (
        <div className="bg-dark-800/70 rounded-2xl p-4 border border-slate-800 space-y-2.5">
          <div className="flex items-center justify-between gap-2">
            <div className="flex items-center gap-2 text-xs font-semibold text-slate-200">
              <Power className="w-4 h-4 text-amber-400" />
              <span>{t('conn.wolTitle')}</span>
            </div>
            <button
              type="button"
              onClick={handleCopyMac}
              className="px-2.5 py-1 rounded-lg bg-dark-900 hover:bg-slate-700 text-[11px] font-semibold text-cyan-300 border border-slate-700 flex items-center gap-1 transition-colors active:scale-95 whitespace-nowrap shrink-0"
            >
              {macCopied ? <Check className="w-3 h-3 text-emerald-400" /> : <Clipboard className="w-3 h-3" />}
              <span>{macCopied ? t('conn.wolMacCopied') : t('conn.wolCopyMac')}</span>
            </button>
          </div>
          <div className="px-3 py-2 rounded-xl bg-dark-900/90 border border-slate-700/70 font-mono text-xs font-bold text-slate-100 tracking-wider text-center select-text">
            {macAddress}
          </div>
          <p className="text-[11px] text-slate-400 leading-relaxed">
            {t('conn.wolHint')}
          </p>
        </div>
      )}

      <button
        type="button"
        onClick={copyDiagnostics}
        className="w-full flex items-center justify-center gap-2 rounded-2xl border border-slate-800/80 bg-dark-800/60 p-3.5 text-xs font-medium text-slate-300 transition-colors hover:bg-dark-800 hover:text-white active:scale-[0.99]"
      >
        {diagnosticsCopied ? <Check className="h-4 w-4 text-emerald-400" /> : <Clipboard className="h-4 w-4 text-cyan-400" />}
        <span>{diagnosticsCopied ? t('conn.diagnosticsCopied') : t('conn.copyDiagnostics', { count: logs.length })}</span>
      </button>
    </div>
  );
};
