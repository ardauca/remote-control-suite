import React, { useEffect, useState } from 'react';
import { wsClient } from '../../protocol/wsClient';
import { useClipboardStore } from '../../stores/clipboardStore';
import { useTranslation } from '../../i18n/useTranslation';
import { Clipboard, ClipboardPaste, Download, Send, Check, Trash2, AlertTriangle } from 'lucide-react';

async function copyToPhoneClipboard(text: string): Promise<boolean> {
  try {
    if (navigator.clipboard?.writeText) {
      await navigator.clipboard.writeText(text);
      return true;
    }
  } catch {
    // Fallback below for HTTP LAN contexts
  }
  try {
    const el = document.createElement('textarea');
    el.value = text;
    el.readOnly = true;
    el.style.position = 'fixed';
    el.style.opacity = '0';
    el.style.fontSize = '16px';
    document.body.appendChild(el);
    el.focus();
    el.select();
    el.setSelectionRange(0, el.value.length);
    const ok = document.execCommand('copy');
    el.remove();
    return ok;
  } catch {
    return false;
  }
}

interface ClipboardCardProps {
  compact?: boolean;
}

export const ClipboardCard: React.FC<ClipboardCardProps> = ({ compact = false }) => {
  const { t } = useTranslation();
  const { text: pcText, truncated, history, lastSyncSeq, clearHistory } = useClipboardStore();
  const [draft, setDraft] = useState('');
  const [feedback, setFeedback] = useState<string | null>(null);
  const [waitingCopy, setWaitingCopy] = useState(false);

  const flash = (msg: string) => {
    setFeedback(msg);
    window.setTimeout(() => setFeedback(null), 2400);
  };

  // When user tapped "Get from PC", auto-copy the updated PC clipboard text to phone once state arrives
  useEffect(() => {
    if (!waitingCopy) return;
    setWaitingCopy(false);
    setDraft(pcText);
    if (!pcText) {
      flash(t('clip.emptyPc'));
      return;
    }
    copyToPhoneClipboard(pcText).then((ok) => {
      if (ok) flash(t('clip.copiedPhone'));
    });
  }, [lastSyncSeq]); // eslint-disable-line react-hooks/exhaustive-deps

  const handleGetFromPc = () => {
    if ('vibrate' in navigator) navigator.vibrate(8);
    setWaitingCopy(true);
    wsClient.send('command', 'clipboard.get', {});
    window.setTimeout(() => setWaitingCopy(false), 3000);
  };

  const handleSendToPc = (paste: boolean) => {
    const value = draft;
    if (!value) return;
    if ('vibrate' in navigator) navigator.vibrate(paste ? 12 : 8);
    wsClient.send('command', 'clipboard.set', { text: value, paste });
    useClipboardStore.getState().pushHistory(value);
    flash(paste ? t('clip.pastedPc') : t('clip.sentPc'));
  };

  return (
    <div className={`bg-dark-800/80 rounded-2xl border border-slate-700/80 shadow-lg ${compact ? 'p-3 space-y-2.5' : 'p-4 space-y-3'}`}>
      <div className="flex items-center justify-between gap-2">
        <div className="flex items-center gap-1.5 text-xs font-bold text-slate-200 uppercase tracking-wider">
          <Clipboard className="w-3.5 h-3.5 text-cyan-400" />
          <span>{t('clip.title')}</span>
        </div>
        {feedback && (
          <span className="inline-flex items-center gap-1 text-[10px] font-semibold text-emerald-400 animate-fadeIn">
            <Check className="w-3 h-3" />
            {feedback}
          </span>
        )}
      </div>

      <textarea
        rows={compact ? 2 : 3}
        value={draft}
        onChange={(e) => setDraft(e.target.value)}
        placeholder={t('clip.placeholder')}
        className="w-full bg-dark-900/90 text-white placeholder-slate-500 text-xs px-3 py-2 rounded-xl border border-slate-700 focus:outline-none focus:border-brand-500 resize-none font-sans select-text"
      />

      {truncated && (
        <div className="flex items-center gap-1.5 text-[10px] text-amber-300">
          <AlertTriangle className="w-3 h-3 shrink-0" />
          <span>{t('clip.truncated')}</span>
        </div>
      )}

      <div className="grid grid-cols-3 gap-1.5">
        <button
          type="button"
          onClick={handleGetFromPc}
          className="py-2 px-2 rounded-xl text-[11px] font-semibold bg-dark-900 hover:bg-slate-800 text-cyan-300 border border-slate-700 flex items-center justify-center gap-1 active:scale-95 transition-all"
        >
          <Download className="w-3.5 h-3.5 shrink-0" />
          <span className="truncate">{t('clip.getFromPc')}</span>
        </button>

        <button
          type="button"
          onClick={() => handleSendToPc(false)}
          disabled={!draft}
          className="py-2 px-2 rounded-xl text-[11px] font-semibold bg-dark-900 hover:bg-slate-800 text-slate-200 border border-slate-700 flex items-center justify-center gap-1 active:scale-95 transition-all disabled:opacity-40"
        >
          <Send className="w-3.5 h-3.5 shrink-0" />
          <span className="truncate">{t('clip.sendToPc')}</span>
        </button>

        <button
          type="button"
          onClick={() => handleSendToPc(true)}
          disabled={!draft}
          className="py-2 px-2 rounded-xl text-[11px] font-semibold bg-brand-500 hover:bg-brand-600 text-white border border-brand-400/50 flex items-center justify-center gap-1 active:scale-95 transition-all disabled:opacity-40"
        >
          <ClipboardPaste className="w-3.5 h-3.5 shrink-0" />
          <span className="truncate">{t('clip.pasteOnPc')}</span>
        </button>
      </div>

      {history.length > 0 && (
        <div className="pt-1 border-t border-slate-700/50 space-y-1.5">
          <div className="flex items-center justify-between text-[10px] text-slate-400">
            <span>{t('clip.history')}</span>
            <button
              type="button"
              onClick={clearHistory}
              className="inline-flex items-center gap-0.5 text-slate-500 hover:text-rose-400 transition-colors"
            >
              <Trash2 className="w-2.5 h-2.5" />
              {t('clip.clearHistory')}
            </button>
          </div>
          <div className="flex flex-wrap gap-1">
            {history.slice(0, 5).map((item, idx) => (
              <button
                key={`${idx}-${item.slice(0, 16)}`}
                type="button"
                onClick={() => setDraft(item)}
                className="max-w-full truncate px-2 py-1 rounded-lg bg-dark-900/90 hover:bg-slate-800 border border-slate-700/70 text-[10px] text-slate-300"
                title={item}
              >
                {item.length > 26 ? `${item.slice(0, 26)}…` : item}
              </button>
            ))}
          </div>
        </div>
      )}
    </div>
  );
};
