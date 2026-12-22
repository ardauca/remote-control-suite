import { create } from 'zustand';
import { DeckExecutedPayload, DeckItem } from '../protocol/protocolTypes';

interface DeckState {
  items: DeckItem[];
  loaded: boolean;
  lastExecution: (DeckExecutedPayload & { at: number }) | null;

  setItems: (items: DeckItem[]) => void;
  setLastExecution: (result: DeckExecutedPayload) => void;
  clearLastExecution: () => void;
}

export const useDeckStore = create<DeckState>((set) => ({
  items: [],
  loaded: false,
  lastExecution: null,

  setItems: (items) => set({ items: Array.isArray(items) ? items : [], loaded: true }),
  setLastExecution: (result) => set({ lastExecution: { ...result, at: Date.now() } }),
  clearLastExecution: () => set({ lastExecution: null })
}));
