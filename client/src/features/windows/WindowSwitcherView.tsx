import React, { useEffect, useState } from 'react';
import { wsClient } from '../../protocol/wsClient';
import { useToolsStore } from '../../stores/toolsStore';
import { useConnectionStore } from '../../stores/connectionStore';
import { useTranslation } from '../../i18n/useTranslation';
import {
  AppWindow,
  RefreshCw,
  Minimize2,
  Maximize2,
  X,
  Crosshair,
  Skull
} from 'lucide-react';

export const WindowSwitcherView: React.FC = () => {
  const { t } = useTranslation();
  const windows = useToolsStore((s) => s.windows);
  const status = useConnectionStore((s) => s.status);
  const isAuthenticated = useConnectionStore((s) => s.isAuthenticated);
  const [confirmKillHwnd, setConfirmKillHwnd] = useState<string | null>(null);

  const refresh = () => {
    if ('vibrate' in navigator) navigator.vibrate(8);
    wsClient.send('command', 'windows.list', {});
  };

  useEffect(() => {
    if (status === 'connected' && isAuthenticated) {
      wsClient.send('command', 'windows.list', {});
    }
  }, [status, isAuthenticated]);

  useEffect(() => {
    if (!confirmKillHwnd) return;
    const timer = window.setTimeout(() => setConfirmKillHwnd(null), 5000);
    return () => window.clearTimeout(timer);
  }, [confirmKillHwnd]);

  const sendAction = (action: 'focus' | 'minimize' | 'maximize' | 'close', hwnd: string, force = false) => {
    if ('vibrate' in navigator) navigator.vibrate(force ? 20 : 8);
    wsClient.send('command', `windows.${action}`, force ? { hwnd, force: true } : { hwnd });
    if (force) setConfirmKillHwnd(null);
  };

  return (
    <div className="w-full space-y-4 pb-16 animate-fadeIn">
      <div className="flex items-center justify-between">
        <div>
          <h2 className="text-lg font-bold text-white flex items-center gap-2">
            <AppWindow className="w-5 h-5 text-cyan-400" />
            {t('win.title')}
          </h2>
          <p className="text-xs text-slate-400">{t('win.subtitle')}</p>
        </div>
        <button
          type="button"
          onClick={refresh}
          aria-label={t('win.refresh')}
          className="p-2 rounded-xl bg-dark-800 hover:bg-dark-700 text-slate-300 border border-slate-700 active:scale-95"
        >
          <RefreshCw className="w-4 h-4" />
        </button>
      </div>

      {windows.length === 0 ? (
        <div className="bg-dark-800/80 rounded-3xl p-8 border border-slate-700/60 text-center text-xs text-slate-500">
          {t('win.empty')}
        </div>
      ) : (
        <div className="space-y-2.5">
          {windows.map((win) => {
            const isConfirmKill = confirmKillHwnd === win.hwnd;
            return (
              <div
                key={win.hwnd}
                className={`bg-dark-800/85 rounded-2xl p-3.5 border shadow-md space-y-2.5 ${
                  win.isForeground ? 'border-brand-400/60' : 'border-slate-700/70'
                }`}
              >
                <div className="flex items-start justify-between gap-2">
                  <div className="min-w-0 flex-1">
                    <div className="text-xs font-bold text-white truncate">{win.title}</div>
                    <div className="flex items-center gap-1.5 mt-0.5 flex-wrap">
                      <span className="text-[10px] font-mono text-slate-400">{win.processName}</span>
                      {win.isForeground && (
                        <span className="px-1.5 py-0.5 rounded bg-brand-500/20 text-brand-300 border border-brand-500/30 text-[9px] font-bold uppercase">
                          {t('win.foreground')}
                        </span>
                      )}
                      {win.isMinimized && (
                        <span className="px-1.5 py-0.5 rounded bg-slate-700/70 text-slate-300 text-[9px] font-bold uppercase">
                          {t('win.minimized')}
                        </span>
                      )}
                      {win.isMaximized && (
                        <span className="px-1.5 py-0.5 rounded bg-emerald-500/15 text-emerald-300 text-[9px] font-bold uppercase">
                          {t('win.maximized')}
                        </span>
                      )}
                    </div>
                  </div>
                </div>

                <div className="grid grid-cols-5 gap-1.5">
                  <button
                    type="button"
                    onClick={() => sendAction('focus', win.hwnd)}
                    className="py-1.5 px-1 rounded-xl bg-brand-500/20 hover:bg-brand-500/30 text-brand-300 border border-brand-500/30 text-[10px] font-semibold flex flex-col items-center gap-0.5 active:scale-95"
                  >
                    <Crosshair className="w-3.5 h-3.5" />
                    <span className="truncate max-w-full">{t('win.focus')}</span>
                  </button>

                  <button
                    type="button"
                    onClick={() => sendAction('minimize', win.hwnd)}
                    className="py-1.5 px-1 rounded-xl bg-dark-900 hover:bg-slate-800 text-slate-300 border border-slate-700 text-[10px] font-semibold flex flex-col items-center gap-0.5 active:scale-95"
                  >
                    <Minimize2 className="w-3.5 h-3.5" />
                    <span className="truncate max-w-full">{t('win.minimize')}</span>
                  </button>

                  <button
                    type="button"
                    onClick={() => sendAction('maximize', win.hwnd)}
                    className="py-1.5 px-1 rounded-xl bg-dark-900 hover:bg-slate-800 text-slate-300 border border-slate-700 text-[10px] font-semibold flex flex-col items-center gap-0.5 active:scale-95"
                  >
                    <Maximize2 className="w-3.5 h-3.5" />
                    <span className="truncate max-w-full">{t('win.maximize')}</span>
                  </button>

                  <button
                    type="button"
                    onClick={() => sendAction('close', win.hwnd, false)}
                    className="py-1.5 px-1 rounded-xl bg-dark-900 hover:bg-rose-950/40 text-rose-300 border border-rose-500/30 text-[10px] font-semibold flex flex-col items-center gap-0.5 active:scale-95"
                  >
                    <X className="w-3.5 h-3.5" />
                    <span className="truncate max-w-full">{t('win.close')}</span>
                  </button>

                  <button
                    type="button"
                    onClick={() => {
                      if (!isConfirmKill) {
                        setConfirmKillHwnd(win.hwnd);
                        return;
                      }
                      sendAction('close', win.hwnd, true);
                    }}
                    className={`py-1.5 px-1 rounded-xl border text-[10px] font-semibold flex flex-col items-center gap-0.5 active:scale-95 ${
                      isConfirmKill
                        ? 'bg-rose-600 text-white border-rose-400 animate-pulse'
                        : 'bg-dark-900 text-slate-400 border-slate-700 hover:text-rose-400'
                    }`}
                    title={t('win.forceKill')}
                  >
                    <Skull className="w-3.5 h-3.5" />
                    <span className="truncate max-w-full">{isConfirmKill ? t('win.forceConfirm') : t('win.forceKill')}</span>
                  </button>
                </div>
              </div>
            );
          })}
        </div>
      )}
    </div>
  );
};
