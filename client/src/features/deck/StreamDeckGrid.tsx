import React, { useEffect, useState } from 'react';
import { wsClient } from '../../protocol/wsClient';
import { DeckItem, DeckItemType } from '../../protocol/protocolTypes';
import { useDeckStore } from '../../stores/deckStore';
import { useConnectionStore } from '../../stores/connectionStore';
import { useTranslation } from '../../i18n/useTranslation';
import {
  Sparkles,
  Globe,
  Music,
  Code2,
  Terminal,
  Folder,
  Activity,
  Monitor,
  Lock,
  Power,
  Zap,
  FileText,
  Calculator,
  MessageSquare,
  Play,
  Sliders,
  Pencil,
  Check,
  Plus,
  Trash2,
  ArrowUp,
  ArrowDown,
  X,
  AlertCircle
} from 'lucide-react';

const ICON_MAP: Record<string, React.FC<{ className?: string }>> = {
  globe: Globe,
  music: Music,
  code: Code2,
  terminal: Terminal,
  folder: Folder,
  activity: Activity,
  monitor: Monitor,
  lock: Lock,
  power: Power,
  zap: Zap,
  file: FileText,
  calc: Calculator,
  chat: MessageSquare,
  play: Play,
  sliders: Sliders,
  sparkles: Sparkles
};

const ICON_KEYS = Object.keys(ICON_MAP);

const COLOR_SWATCHES = [
  { id: 'sky', bg: 'bg-sky-500/15 border-sky-500/40 hover:border-sky-400', text: 'text-sky-300', dot: 'bg-sky-400' },
  { id: 'cyan', bg: 'bg-cyan-500/15 border-cyan-500/40 hover:border-cyan-400', text: 'text-cyan-300', dot: 'bg-cyan-400' },
  { id: 'emerald', bg: 'bg-emerald-500/15 border-emerald-500/40 hover:border-emerald-400', text: 'text-emerald-300', dot: 'bg-emerald-400' },
  { id: 'amber', bg: 'bg-amber-500/15 border-amber-500/40 hover:border-amber-400', text: 'text-amber-300', dot: 'bg-amber-400' },
  { id: 'rose', bg: 'bg-rose-500/15 border-rose-500/40 hover:border-rose-400', text: 'text-rose-300', dot: 'bg-rose-400' },
  { id: 'indigo', bg: 'bg-indigo-500/15 border-indigo-500/40 hover:border-indigo-400', text: 'text-indigo-300', dot: 'bg-indigo-400' },
  { id: 'purple', bg: 'bg-purple-500/15 border-purple-500/40 hover:border-purple-400', text: 'text-purple-300', dot: 'bg-purple-400' },
  { id: 'slate', bg: 'bg-slate-700/30 border-slate-600/60 hover:border-slate-400', text: 'text-slate-200', dot: 'bg-slate-300' }
];

function getColorStyle(color: string) {
  return COLOR_SWATCHES.find((c) => c.id === color) ?? COLOR_SWATCHES[0];
}

function getIconComponent(icon: string) {
  return ICON_MAP[icon?.toLowerCase()] ?? Sparkles;
}

function makeBlankItem(): DeckItem {
  return {
    id: `tile-${Date.now()}-${Math.random().toString(36).slice(2, 6)}`,
    title: '',
    icon: 'zap',
    color: 'sky',
    type: 'app',
    target: ''
  };
}

export const StreamDeckGrid: React.FC = () => {
  const { t } = useTranslation();
  const { items, lastExecution } = useDeckStore();
  const status = useConnectionStore((s) => s.status);
  const isAuthenticated = useConnectionStore((s) => s.isAuthenticated);

  const [isEditing, setIsEditing] = useState(false);
  const [draftItems, setDraftItems] = useState<DeckItem[]>([]);
  const [editingItem, setEditingItem] = useState<DeckItem | null>(null);
  const [isNewItem, setIsNewItem] = useState(false);
  const [toast, setToast] = useState<{ ok: boolean; text: string } | null>(null);

  useEffect(() => {
    if (status === 'connected' && isAuthenticated) {
      wsClient.send('command', 'deck.get', {});
    }
  }, [status, isAuthenticated]);

  useEffect(() => {
    if (!lastExecution) return;
    const match = items.find((i) => i.id === lastExecution.id);
    const title = match?.title ?? lastExecution.id;
    setToast({
      ok: lastExecution.ok,
      text: lastExecution.ok
        ? t('deck.executedOk', { title })
        : t('deck.executedFail', { msg: lastExecution.message || 'error' })
    });
    const timer = window.setTimeout(() => setToast(null), 2400);
    return () => window.clearTimeout(timer);
  }, [lastExecution]); // eslint-disable-line react-hooks/exhaustive-deps

  const startEdit = () => {
    setDraftItems(items.map((x) => ({ ...x })));
    setIsEditing(true);
  };

  const finishEdit = () => {
    setIsEditing(false);
    setEditingItem(null);
    wsClient.send('command', 'deck.save', { items: draftItems });
    setToast({ ok: true, text: t('deck.saved') });
    window.setTimeout(() => setToast(null), 2000);
  };

  const handleTileTap = (item: DeckItem) => {
    if (isEditing) {
      setIsNewItem(false);
      setEditingItem({ ...item });
      return;
    }
    if ('vibrate' in navigator) navigator.vibrate(12);
    wsClient.send('command', 'deck.execute', { id: item.id });
  };

  const moveDraftItem = (idx: number, delta: number) => {
    const nextIdx = idx + delta;
    if (nextIdx < 0 || nextIdx >= draftItems.length) return;
    const copy = [...draftItems];
    const [moved] = copy.splice(idx, 1);
    copy.splice(nextIdx, 0, moved);
    setDraftItems(copy);
  };

  const deleteDraftItem = (id: string) => {
    setDraftItems((prev) => prev.filter((x) => x.id !== id));
    if (editingItem?.id === id) setEditingItem(null);
  };

  const saveEditingItem = (e: React.FormEvent) => {
    e.preventDefault();
    if (!editingItem || !editingItem.title.trim() || !editingItem.target.trim()) return;
    const clean: DeckItem = {
      ...editingItem,
      title: editingItem.title.trim(),
      target: editingItem.target.trim()
    };
    if (isNewItem) {
      setDraftItems((prev) => [...prev, clean].slice(0, 40));
    } else {
      setDraftItems((prev) => prev.map((x) => (x.id === clean.id ? clean : x)));
    }
    setEditingItem(null);
  };

  const visibleItems = isEditing ? draftItems : items;

  const targetHint = (type: DeckItemType) => {
    switch (type) {
      case 'url': return t('deck.targetHintUrl');
      case 'shortcut': return t('deck.targetHintShortcut');
      case 'media': return t('deck.targetHintMedia');
      case 'power': return t('deck.targetHintPower');
      default: return t('deck.targetHintApp');
    }
  };

  return (
    <div className="shrink-0 bg-dark-800/80 rounded-3xl p-4 border border-slate-700/60 shadow-xl space-y-3">
      <div className="flex items-center justify-between gap-2">
        <div className="flex items-center gap-2 text-xs font-bold text-slate-200 uppercase tracking-wider">
          <Sparkles className="w-4 h-4 text-cyan-400" />
          <span>{t('deck.title')}</span>
        </div>

        <div className="flex items-center gap-1.5">
          {toast && !isEditing && (
            <span className={`text-[10px] font-medium flex items-center gap-1 animate-fadeIn ${toast.ok ? 'text-emerald-400' : 'text-rose-400'}`}>
              {toast.ok ? <Check className="w-3 h-3" /> : <AlertCircle className="w-3 h-3" />}
              <span className="max-w-[110px] truncate">{toast.text}</span>
            </span>
          )}

          {isEditing && (
            <button
              type="button"
              onClick={() => {
                setIsNewItem(true);
                setEditingItem(makeBlankItem());
              }}
              className="px-2.5 py-1 rounded-xl text-[11px] font-semibold bg-cyan-500/20 text-cyan-300 border border-cyan-500/40 flex items-center gap-1 active:scale-95"
            >
              <Plus className="w-3 h-3" />
              {t('deck.add')}
            </button>
          )}

          <button
            type="button"
            onClick={isEditing ? finishEdit : startEdit}
            className={`px-2.5 py-1 rounded-xl text-[11px] font-semibold border flex items-center gap-1 active:scale-95 transition-colors ${
              isEditing
                ? 'bg-emerald-500 text-white border-emerald-400'
                : 'bg-dark-900 text-slate-300 border-slate-700 hover:text-white'
            }`}
          >
            {isEditing ? <Check className="w-3 h-3" /> : <Pencil className="w-3 h-3" />}
            {isEditing ? t('deck.done') : t('deck.edit')}
          </button>
        </div>
      </div>

      {visibleItems.length === 0 ? (
        <div className="py-6 text-center text-xs text-slate-500">{t('deck.empty')}</div>
      ) : (
        <div className="grid grid-cols-4 gap-2">
          {visibleItems.map((item, idx) => {
            const Icon = getIconComponent(item.icon);
            const cs = getColorStyle(item.color);
            return (
              <div key={item.id} className="relative">
                <button
                  type="button"
                  onClick={() => handleTileTap(item)}
                  className={`w-full h-[68px] rounded-2xl border flex flex-col items-center justify-center gap-1 px-1 transition-all active:scale-90 shadow-md ${cs.bg}`}
                  title={item.title}
                  aria-label={item.title}
                >
                  <Icon className={`w-5 h-5 ${cs.text}`} />
                  <span className="text-[10px] font-semibold text-slate-100 truncate max-w-full leading-tight">
                    {item.title}
                  </span>
                </button>

                {isEditing && (
                  <div className="flex items-center justify-between gap-0.5 mt-1">
                    <button
                      type="button"
                      onClick={() => moveDraftItem(idx, -1)}
                      disabled={idx === 0}
                      className="flex-1 py-0.5 rounded bg-dark-900 text-slate-400 border border-slate-700 flex items-center justify-center disabled:opacity-30"
                      aria-label={t('deck.moveUp')}
                    >
                      <ArrowUp className="w-2.5 h-2.5" />
                    </button>
                    <button
                      type="button"
                      onClick={() => moveDraftItem(idx, 1)}
                      disabled={idx === draftItems.length - 1}
                      className="flex-1 py-0.5 rounded bg-dark-900 text-slate-400 border border-slate-700 flex items-center justify-center disabled:opacity-30"
                      aria-label={t('deck.moveDown')}
                    >
                      <ArrowDown className="w-2.5 h-2.5" />
                    </button>
                    <button
                      type="button"
                      onClick={() => deleteDraftItem(item.id)}
                      className="flex-1 py-0.5 rounded bg-rose-950/60 text-rose-400 border border-rose-500/40 flex items-center justify-center"
                      aria-label={t('deck.delete')}
                    >
                      <Trash2 className="w-2.5 h-2.5" />
                    </button>
                  </div>
                )}
              </div>
            );
          })}
        </div>
      )}

      {/* Tile Editor Modal */}
      {editingItem && (
        <div className="fixed inset-0 z-50 bg-black/75 backdrop-blur-sm flex items-center justify-center p-4">
          <form onSubmit={saveEditingItem} className="w-full max-w-sm bg-dark-900 border border-slate-700 rounded-3xl p-5 space-y-3 shadow-2xl">
            <div className="flex items-center justify-between">
              <h3 className="text-sm font-bold text-white">{isNewItem ? t('deck.newItem') : t('deck.editItem')}</h3>
              <button
                type="button"
                onClick={() => setEditingItem(null)}
                className="p-1.5 rounded-lg text-slate-400 hover:text-white hover:bg-slate-800"
              >
                <X className="w-4 h-4" />
              </button>
            </div>

            <div className="space-y-1">
              <label className="text-[11px] font-semibold text-slate-400">{t('deck.labelTitle')}</label>
              <input
                type="text"
                maxLength={24}
                required
                value={editingItem.title}
                onChange={(e) => setEditingItem({ ...editingItem, title: e.target.value })}
                className="w-full px-3 py-2 rounded-xl bg-dark-800 border border-slate-700 text-xs text-white focus:outline-none focus:border-brand-500"
              />
            </div>

            <div className="grid grid-cols-2 gap-2">
              <div className="space-y-1">
                <label className="text-[11px] font-semibold text-slate-400">{t('deck.labelType')}</label>
                <select
                  value={editingItem.type}
                  onChange={(e) => setEditingItem({ ...editingItem, type: e.target.value as DeckItemType })}
                  className="w-full px-2.5 py-2 rounded-xl bg-dark-800 border border-slate-700 text-xs text-white focus:outline-none focus:border-brand-500"
                >
                  <option value="app">{t('deck.typeApp')}</option>
                  <option value="url">{t('deck.typeUrl')}</option>
                  <option value="shortcut">{t('deck.typeShortcut')}</option>
                  <option value="media">{t('deck.typeMedia')}</option>
                  <option value="power">{t('deck.typePower')}</option>
                </select>
              </div>
              <div className="space-y-1">
                <label className="text-[11px] font-semibold text-slate-400">{t('deck.labelTarget')}</label>
                <input
                  type="text"
                  required
                  value={editingItem.target}
                  onChange={(e) => setEditingItem({ ...editingItem, target: e.target.value })}
                  placeholder={targetHint(editingItem.type)}
                  className="w-full px-3 py-2 rounded-xl bg-dark-800 border border-slate-700 text-xs text-white font-mono focus:outline-none focus:border-brand-500"
                />
              </div>
            </div>

            <div className="space-y-1">
              <label className="text-[11px] font-semibold text-slate-400">{t('deck.labelIcon')}</label>
              <div className="grid grid-cols-8 gap-1">
                {ICON_KEYS.map((key) => {
                  const Ic = ICON_MAP[key];
                  const active = editingItem.icon === key;
                  return (
                    <button
                      key={key}
                      type="button"
                      onClick={() => setEditingItem({ ...editingItem, icon: key })}
                      className={`h-8 rounded-lg border flex items-center justify-center ${
                        active
                          ? 'bg-brand-500/30 border-brand-400 text-white'
                          : 'bg-dark-800 border-slate-700 text-slate-400'
                      }`}
                    >
                      <Ic className="w-4 h-4" />
                    </button>
                  );
                })}
              </div>
            </div>

            <div className="space-y-1">
              <label className="text-[11px] font-semibold text-slate-400">{t('deck.labelColor')}</label>
              <div className="flex items-center gap-2">
                {COLOR_SWATCHES.map((sw) => (
                  <button
                    key={sw.id}
                    type="button"
                    onClick={() => setEditingItem({ ...editingItem, color: sw.id })}
                    className={`w-6 h-6 rounded-full ${sw.dot} transition-transform ${
                      editingItem.color === sw.id ? 'ring-2 ring-white scale-110' : 'opacity-70'
                    }`}
                  />
                ))}
              </div>
            </div>

            <div className="flex gap-2 pt-2">
              <button
                type="button"
                onClick={() => setEditingItem(null)}
                className="flex-1 py-2.5 rounded-xl bg-dark-800 border border-slate-700 text-xs font-semibold text-slate-300"
              >
                {t('common.cancel')}
              </button>
              <button
                type="submit"
                className="flex-1 py-2.5 rounded-xl bg-brand-500 hover:bg-brand-600 text-xs font-bold text-white"
              >
                {t('deck.save')}
              </button>
            </div>
          </form>
        </div>
      )}
    </div>
  );
};
