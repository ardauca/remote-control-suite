import { create } from 'zustand';
import { SystemTelemetryStatePayload, WindowItem } from '../protocol/protocolTypes';

interface ToolsState {
  windows: WindowItem[];
  windowsLoaded: boolean;
  telemetry: SystemTelemetryStatePayload | null;

  setWindows: (windows: WindowItem[]) => void;
  setTelemetry: (telemetry: SystemTelemetryStatePayload) => void;
}

export const useToolsStore = create<ToolsState>((set) => ({
  windows: [],
  windowsLoaded: false,
  telemetry: null,

  setWindows: (windows) => set({ windows: Array.isArray(windows) ? windows : [], windowsLoaded: true }),
  setTelemetry: (telemetry) => set({ telemetry })
}));
