import React, { useEffect, useRef, useState } from 'react';
import { wsClient } from '../../protocol/wsClient';
import { useToolsStore } from '../../stores/toolsStore';
import { useConnectionStore } from '../../stores/connectionStore';
import { useTranslation } from '../../i18n/useTranslation';
import {
  Cpu,
  HardDrive,
  MemoryStick,
  ArrowDown,
  ArrowUp,
  Clock,
  Sun,
  MonitorCog
} from 'lucide-react';

function formatUptime(seconds: number, d: string, h: string, m: string): string {
  if (!Number.isFinite(seconds) || seconds < 0) return '--';
  const days = Math.floor(seconds / 86400);
  const hours = Math.floor((seconds % 86400) / 3600);
  const mins = Math.floor((seconds % 3600) / 60);
  if (days > 0) return `${days}${d} ${hours}${h} ${mins}${m}`;
  if (hours > 0) return `${hours}${h} ${mins}${m}`;
  return `${mins}${m}`;
}

function formatRate(kbps: number): string {
  if (!Number.isFinite(kbps) || kbps <= 0) return '0 KB/s';
  if (kbps >= 1024) return `${(kbps / 1024).toFixed(1)} MB/s`;
  return `${kbps.toFixed(0)} KB/s`;
}

function barColor(pct: number): string {
  if (pct >= 85) return 'bg-rose-500';
  if (pct >= 65) return 'bg-amber-400';
  return 'bg-emerald-400';
}

export const SystemMonitorView: React.FC = () => {
  const { t } = useTranslation();
  const telemetry = useToolsStore((s) => s.telemetry);
  const status = useConnectionStore((s) => s.status);
  const isAuthenticated = useConnectionStore((s) => s.isAuthenticated);

  const [brightnessDraft, setBrightnessDraft] = useState<number | null>(null);
  const throttleRef = useRef<number | null>(null);

  useEffect(() => {
    if (status !== 'connected' || !isAuthenticated) return;
    wsClient.send('command', 'telemetry.subscribe', {});
    wsClient.send('command', 'telemetry.request', {});

    return () => {
      if (throttleRef.current !== null) window.clearTimeout(throttleRef.current);
      if (wsClient.isConnected()) {
        wsClient.send('command', 'telemetry.unsubscribe', {});
      }
    };
  }, [status, isAuthenticated]);

  const effectiveBrightness = brightnessDraft ?? telemetry?.brightness ?? 50;

  const handleBrightnessChange = (val: number) => {
    setBrightnessDraft(val);
    if (throttleRef.current !== null) window.clearTimeout(throttleRef.current);
    throttleRef.current = window.setTimeout(() => {
      wsClient.send('command', 'display.setBrightness', { level: val });
      setBrightnessDraft(null);
    }, 120);
  };

  if (!telemetry) {
    return (
      <div className="bg-dark-800/80 rounded-3xl p-8 border border-slate-700/60 text-center text-xs text-slate-400">
        {t('sys.waiting')}
      </div>
    );
  }

  const cpuPct = Math.max(0, Math.min(100, Math.round(telemetry.cpuPercent ?? 0)));
  const ramPct = Math.max(0, Math.min(100, Math.round(telemetry.ramPercent ?? (telemetry.ramTotalGb > 0 ? (telemetry.ramUsedGb / telemetry.ramTotalGb) * 100 : 0))));

  return (
    <div className="w-full space-y-4 pb-16 animate-fadeIn">
      <div>
        <h2 className="text-lg font-bold text-white flex items-center gap-2">
          <Cpu className="w-5 h-5 text-emerald-400" />
          {t('sys.title')}
        </h2>
        <p className="text-xs text-slate-400">{t('sys.subtitle')}</p>
      </div>

      {/* CPU & RAM */}
      <div className="grid grid-cols-2 gap-3">
        <div className="bg-dark-800/80 rounded-2xl p-4 border border-slate-700/60 space-y-2 shadow-md">
          <div className="flex items-center justify-between text-xs text-slate-400">
            <span className="font-semibold">{t('sys.cpu')}</span>
            <Cpu className="w-4 h-4 text-cyan-400" />
          </div>
          <div className="text-2xl font-black font-mono text-white">{cpuPct}%</div>
          <div className="w-full h-2 rounded-full bg-dark-900 overflow-hidden">
            <div className={`h-full transition-all duration-300 ${barColor(cpuPct)}`} style={{ width: `${cpuPct}%` }} />
          </div>
        </div>

        <div className="bg-dark-800/80 rounded-2xl p-4 border border-slate-700/60 space-y-2 shadow-md">
          <div className="flex items-center justify-between text-xs text-slate-400">
            <span className="font-semibold">{t('sys.ram')}</span>
            <MemoryStick className="w-4 h-4 text-indigo-400" />
          </div>
          <div className="text-2xl font-black font-mono text-white">{ramPct}%</div>
          <div className="text-[10px] font-mono text-slate-400">
            {telemetry.ramUsedGb.toFixed(1)} / {telemetry.ramTotalGb.toFixed(1)} GB
          </div>
          <div className="w-full h-2 rounded-full bg-dark-900 overflow-hidden">
            <div className={`h-full transition-all duration-300 ${barColor(ramPct)}`} style={{ width: `${ramPct}%` }} />
          </div>
        </div>
      </div>

      {/* Network & Uptime */}
      <div className="grid grid-cols-2 gap-3">
        <div className="bg-dark-800/80 rounded-2xl p-4 border border-slate-700/60 space-y-2 shadow-md">
          <div className="text-xs font-semibold text-slate-400">{t('sys.network')}</div>
          <div className="flex items-center justify-between text-xs font-mono">
            <span className="inline-flex items-center gap-1 text-emerald-400">
              <ArrowDown className="w-3.5 h-3.5" />
              {t('sys.download')}
            </span>
            <span className="font-bold text-white">{formatRate(telemetry.netRxKbps)}</span>
          </div>
          <div className="flex items-center justify-between text-xs font-mono">
            <span className="inline-flex items-center gap-1 text-sky-400">
              <ArrowUp className="w-3.5 h-3.5" />
              {t('sys.upload')}
            </span>
            <span className="font-bold text-white">{formatRate(telemetry.netTxKbps)}</span>
          </div>
        </div>

        <div className="bg-dark-800/80 rounded-2xl p-4 border border-slate-700/60 space-y-2 shadow-md flex flex-col justify-between">
          <div className="flex items-center justify-between text-xs text-slate-400">
            <span className="font-semibold">{t('sys.uptime')}</span>
            <Clock className="w-4 h-4 text-amber-400" />
          </div>
          <div className="text-lg font-bold font-mono text-white">
            {formatUptime(telemetry.uptimeSeconds, t('sys.daysShort'), t('sys.hoursShort'), t('sys.minutesShort'))}
          </div>
        </div>
      </div>

      {/* Optional GPU Card */}
      {telemetry.gpuName && (
        <div className="bg-dark-800/80 rounded-2xl p-4 border border-slate-700/60 space-y-2 shadow-md">
          <div className="flex items-center justify-between">
            <div className="flex items-center gap-2 text-xs font-semibold text-slate-300 min-w-0">
              <MonitorCog className="w-4 h-4 text-purple-400 shrink-0" />
              <span className="truncate">{telemetry.gpuName}</span>
            </div>
            {typeof telemetry.gpuPercent === 'number' && (
              <span className="text-xs font-mono font-bold text-white">{Math.round(telemetry.gpuPercent)}%</span>
            )}
          </div>
          {typeof telemetry.gpuPercent === 'number' && (
            <div className="w-full h-2 rounded-full bg-dark-900 overflow-hidden">
              <div
                className={`h-full transition-all duration-300 ${barColor(telemetry.gpuPercent)}`}
                style={{ width: `${Math.max(0, Math.min(100, telemetry.gpuPercent))}%` }}
              />
            </div>
          )}
        </div>
      )}

      {/* Disks */}
      {Array.isArray(telemetry.disks) && telemetry.disks.length > 0 && (
        <div className="bg-dark-800/80 rounded-3xl p-4 border border-slate-700/60 shadow-xl space-y-3">
          <div className="flex items-center gap-2 text-xs font-bold text-slate-200 uppercase tracking-wider">
            <HardDrive className="w-4 h-4 text-cyan-400" />
            <span>{t('sys.disks')}</span>
          </div>
          <div className="space-y-2.5">
            {telemetry.disks.map((disk) => {
              const total = disk.totalGb || 0;
              const free = disk.freeGb || 0;
              const pct = typeof disk.usedPercent === 'number'
                ? Math.round(disk.usedPercent)
                : total > 0
                ? Math.round(((total - free) / total) * 100)
                : 0;
              return (
                <div key={disk.name} className="bg-dark-900/80 rounded-xl p-3 border border-slate-700/50 space-y-1.5">
                  <div className="flex items-center justify-between text-xs">
                    <span className="font-bold text-slate-100">
                      {disk.name} {disk.label ? `(${disk.label})` : ''}
                    </span>
                    <span className="font-mono text-[11px] text-slate-400">
                      {t('sys.diskFree', { free: free.toFixed(0), total: total.toFixed(0) })}
                    </span>
                  </div>
                  <div className="w-full h-2 rounded-full bg-dark-800 overflow-hidden">
                    <div className={`h-full transition-all duration-300 ${barColor(pct)}`} style={{ width: `${Math.max(0, Math.min(100, pct))}%` }} />
                  </div>
                </div>
              );
            })}
          </div>
        </div>
      )}

      {/* Display Brightness */}
      <div className="bg-dark-800/80 rounded-3xl p-4 border border-slate-700/60 shadow-xl space-y-2.5">
        <div className="flex items-center justify-between">
          <div className="flex items-center gap-2 text-xs font-bold text-slate-200 uppercase tracking-wider">
            <Sun className="w-4 h-4 text-amber-400" />
            <span>{t('sys.brightness')}</span>
          </div>
          {telemetry.brightnessSupported && (
            <span className="text-xs font-mono font-bold text-amber-300">{Math.round(effectiveBrightness)}%</span>
          )}
        </div>

        {telemetry.brightnessSupported ? (
          <input
            type="range"
            min="0"
            max="100"
            step="1"
            value={effectiveBrightness}
            onChange={(e) => handleBrightnessChange(parseInt(e.target.value, 10))}
            className="w-full h-3 bg-dark-900 rounded-lg appearance-none cursor-pointer accent-amber-400"
            aria-label={t('sys.brightness')}
          />
        ) : (
          <p className="text-[11px] text-slate-400">{t('sys.brightnessUnsupported')}</p>
        )}
      </div>
    </div>
  );
};
