import { create } from 'zustand';
import { ClipboardStatePayload } from '../protocol/protocolTypes';

const HISTORY_KEY = 'remote_suite_clipboard_history';
const MAX_HISTORY = 5;

function loadHistory(): string[] {
  try {
    const raw = localStorage.getItem(HISTORY_KEY);
    if (!raw) return [];
    const parsed = JSON.parse(raw);
    if (Array.isArray(parsed)) {
      return parsed.filter((x): x is string => typeof x === 'string' && x.length > 0).slice(0, MAX_HISTORY);
    }
  } catch {
    // ignore storage errors
  }
  return [];
}

function saveHistory(history: string[]) {
  try {
    localStorage.setItem(HISTORY_KEY, JSON.stringify(history.slice(0, MAX_HISTORY)));
  } catch {
    // ignore storage errors
  }
}

interface ClipboardState {
  text: string;
  updatedAt: string | number | null;
  truncated: boolean;
  history: string[];
  lastSyncSeq: number;

  setClipboardState: (payload: ClipboardStatePayload) => void;
  pushHistory: (text: string) => void;
  clearHistory: () => void;
}

export const useClipboardStore = create<ClipboardState>((set, get) => ({
  text: '',
  updatedAt: null,
  truncated: false,
  history: loadHistory(),
  lastSyncSeq: 0,

  setClipboardState: (payload) => {
    const nextText = typeof payload.text === 'string' ? payload.text : '';
    const updatedHistory = nextText
      ? [nextText, ...get().history.filter((x) => x !== nextText)].slice(0, MAX_HISTORY)
      : get().history;
    if (nextText) saveHistory(updatedHistory);

    set((state) => ({
      text: nextText,
      updatedAt: payload.updatedAt ?? Date.now(),
      truncated: Boolean(payload.truncated),
      history: updatedHistory,
      lastSyncSeq: state.lastSyncSeq + 1
    }));
  },

  pushHistory: (text) => {
    if (!text) return;
    const next = [text, ...get().history.filter((x) => x !== text)].slice(0, MAX_HISTORY);
    saveHistory(next);
    set({ history: next });
  },

  clearHistory: () => {
    saveHistory([]);
    set({ history: [] });
  }
}));
