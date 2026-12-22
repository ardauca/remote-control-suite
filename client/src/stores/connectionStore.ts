import { create } from 'zustand';
import { ConnectionStatus, ServerHelloPayload } from '../protocol/protocolTypes';
import { useLanguageStore } from '../i18n/useTranslation';

export type ConnectionProfile = 'local' | 'remote';

export interface LogEntry {
  id: string;
  time: string;
  level: 'info' | 'warn' | 'error' | 'success';
  message: string;
}

interface HealthResponse {
  status?: string;
  permanentUrl?: string;
  mdnsHost?: string;
  remoteUrl?: string | null;
  tailscaleIp?: string | null;
  tailscaleDns?: string | null;
  macAddress?: string | null;
  language?: string | null;
}

interface ConnectionState {
  status: ConnectionStatus;
  serverUrl: string;
  localUrl: string;
  remoteUrl: string;
  activeProfile: ConnectionProfile;
  macAddress: string | null;
  latency: number | null;
  serverInfo: ServerHelloPayload | null;
  lastHeartbeat: number | null;
  reconnectAttempts: number;
  profileFallbackUsed: boolean;
  logs: LogEntry[];

  // Authentication & Pairing State
  authToken: string;
  isAuthenticating: boolean;
  isAuthenticated: boolean;
  deviceId: string | null;
  deviceName: string | null;
  capabilities: string[];
  authError: string | null;

  // Ephemeral QR Auto-Pair State (memory only, never persisted)
  pendingPairPin: string | null;
  autoPairAttempted: boolean;

  // Actions
  setStatus: (status: ConnectionStatus) => void;
  setServerUrl: (url: string) => void;
  setLocalUrl: (url: string) => void;
  setRemoteUrl: (url: string) => void;
  switchProfile: (profile: ConnectionProfile, opts?: { markFallback?: boolean }) => string;
  resetServerUrl: () => void;
  fetchHealthInfo: () => Promise<void>;
  setLatency: (latency: number) => void;
  setServerInfo: (info: ServerHelloPayload | null) => void;
  setLastHeartbeat: (timestamp: number) => void;
  incrementReconnectAttempts: () => void;
  resetReconnectAttempts: () => void;
  addLog: (level: LogEntry['level'], message: string) => void;
  clearLogs: () => void;

  setAuthToken: (token: string | null) => void;
  setAuthenticating: (isAuthenticating: boolean) => void;
  setAuthenticated: (isAuth: boolean, caps?: string[], deviceId?: string, deviceName?: string) => void;
  setAuthError: (err: string | null) => void;
  clearAuth: () => void;
  revokeAllSessions: () => void;

  setPendingPairPin: (pin: string | null) => void;
  setAutoPairAttempted: (attempted: boolean) => void;
}

const IPV4_REGEX = /^\d{1,3}(\.\d{1,3}){3}$/;
const STORAGE_WS_URL = 'remote_suite_ws_url';
const STORAGE_LOCAL_URL = 'remote_suite_local_url';
const STORAGE_REMOTE_URL = 'remote_suite_remote_url';
const STORAGE_ACTIVE_PROFILE = 'remote_suite_active_profile';
const STORAGE_MAC = 'remote_suite_mac_address';

function isTailscaleHost(hostname: string): boolean {
  const lower = hostname.toLowerCase();
  if (lower.endsWith('.ts.net') && lower.length > '.ts.net'.length) return true;
  if (IPV4_REGEX.test(lower)) {
    const parts = lower.split('.').map(Number);
    if (parts[0] === 100 && parts[1] >= 64 && parts[1] <= 127) return true;
  }
  return false;
}

// Convert http(s):// or ws(s):// URL into a valid WebSocket endpoint URL ending in /ws
export const deriveWsUrl = (rawUrl: string): string => {
  const trimmed = rawUrl.trim();
  if (!trimmed) return '';

  const withScheme = /^[a-z]+:\/\//i.test(trimmed) ? trimmed : `http://${trimmed}`;
  try {
    const parsed = new URL(withScheme);
    const isSecure = parsed.protocol === 'https:' || parsed.protocol === 'wss:';
    parsed.protocol = isSecure ? 'wss:' : 'ws:';

    if (!parsed.pathname || parsed.pathname === '/') {
      parsed.pathname = '/ws';
    }
    parsed.search = '';
    parsed.hash = '';
    return parsed.toString().replace(/\/$/, '').endsWith('/ws')
      ? parsed.toString().replace(/\/$/, '')
      : `${parsed.toString().replace(/\/$/, '')}`;
  } catch {
    return trimmed;
  }
};

// Compute default WS URL from current browser URL
export const getDefaultServerUrl = (): string => {
  const protocol = window.location.protocol === 'https:' ? 'wss:' : 'ws:';
  const host = window.location.hostname || 'localhost';
  const port = window.location.port === '3000'
    ? '52520'
    : window.location.port
    ? window.location.port
    : window.location.protocol === 'https:'
    ? ''
    : '52520';
  return `${protocol}//${host}${port ? `:${port}` : ''}/ws`;
};

const getInitialLocalUrl = (): string => {
  const defaultUrl = getDefaultServerUrl();
  const pageHost = (window.location.hostname || '').toLowerCase();
  const savedLocal = localStorage.getItem(STORAGE_LOCAL_URL)?.trim();
  const legacySaved = localStorage.getItem(STORAGE_WS_URL)?.trim();
  const candidate = savedLocal || (!isTailscaleHost(pageHost) ? legacySaved : '') || '';

  if (!candidate) {
    return isTailscaleHost(pageHost) ? '' : defaultUrl;
  }

  try {
    const savedHost = new URL(deriveWsUrl(candidate)).hostname.toLowerCase();
    const pageIsLocalOrLan = pageHost.endsWith('.local') || (IPV4_REGEX.test(pageHost) && !isTailscaleHost(pageHost));

    // Ignore stale saved numeric IPv4 override when served from a .local hostname or another LAN IP
    if (IPV4_REGEX.test(savedHost) && pageIsLocalOrLan && savedHost !== pageHost) {
      return defaultUrl;
    }
  } catch {
    return isTailscaleHost(pageHost) ? '' : defaultUrl;
  }

  return deriveWsUrl(candidate);
};

const getInitialRemoteUrl = (): string => {
  const pageHost = (window.location.hostname || '').toLowerCase();
  if (isTailscaleHost(pageHost)) {
    return getDefaultServerUrl();
  }
  const savedRemote = localStorage.getItem(STORAGE_REMOTE_URL)?.trim();
  return savedRemote ? deriveWsUrl(savedRemote) : '';
};

const getInitialProfile = (localUrl: string, remoteUrl: string): ConnectionProfile => {
  const pageHost = (window.location.hostname || '').toLowerCase();
  if (isTailscaleHost(pageHost)) return 'remote';
  const saved = localStorage.getItem(STORAGE_ACTIVE_PROFILE);
  if (saved === 'remote' && remoteUrl) return 'remote';
  if (saved === 'local' && localUrl) return 'local';
  return localUrl ? 'local' : remoteUrl ? 'remote' : 'local';
};

// Extract and immediately strip ?pair=XXXXXX from URL bar (runs once at module init, safe under React StrictMode)
const extractAndStripInitialPairPin = (): string | null => {
  if (typeof window === 'undefined') return null;
  try {
    const url = new URL(window.location.href);
    const rawPair = url.searchParams.get('pair');
    if (!rawPair) return null;

    const cleanDigits = rawPair.replace(/\D/g, '');
    url.searchParams.delete('pair');
    const nextSearch = url.searchParams.toString();
    const nextUrl = `${url.pathname}${nextSearch ? `?${nextSearch}` : ''}${url.hash}`;
    window.history.replaceState({}, document.title, nextUrl);

    if (/^\d{6}$/.test(cleanDigits)) {
      return cleanDigits;
    }
  } catch {
    // ignore malformed URL
  }
  return null;
};

const initialLocalUrl = getInitialLocalUrl();
const initialRemoteUrl = getInitialRemoteUrl();
const initialProfile = getInitialProfile(initialLocalUrl, initialRemoteUrl);
const initialServerUrl =
  (initialProfile === 'remote' ? initialRemoteUrl : initialLocalUrl) || getDefaultServerUrl();
const initialPendingPairPin = extractAndStripInitialPairPin();

export const useConnectionStore = create<ConnectionState>((set, get) => ({
  status: 'disconnected',
  serverUrl: initialServerUrl,
  localUrl: initialLocalUrl || getDefaultServerUrl(),
  remoteUrl: initialRemoteUrl,
  activeProfile: initialProfile,
  macAddress: localStorage.getItem(STORAGE_MAC) || null,
  latency: null,
  serverInfo: null,
  lastHeartbeat: null,
  reconnectAttempts: 0,
  profileFallbackUsed: false,
  logs: [],

  authToken: localStorage.getItem('remote_suite_auth_token') || '',
  isAuthenticating: false,
  isAuthenticated: false,
  deviceId: null,
  deviceName: null,
  capabilities: [],
  authError: null,

  pendingPairPin: initialPendingPairPin,
  autoPairAttempted: false,

  setStatus: (status) => {
    if (status === 'connected') {
      set({ status, profileFallbackUsed: false });
    } else {
      set({ status });
    }
  },

  setServerUrl: (url) => {
    const normalized = deriveWsUrl(url);
    const { activeProfile } = get();
    const defaultUrl = getDefaultServerUrl();
    if (!normalized || normalized === defaultUrl) {
      localStorage.removeItem(STORAGE_WS_URL);
      if (activeProfile === 'remote') {
        localStorage.removeItem(STORAGE_REMOTE_URL);
        set({ serverUrl: defaultUrl, remoteUrl: defaultUrl });
      } else {
        localStorage.removeItem(STORAGE_LOCAL_URL);
        set({ serverUrl: defaultUrl, localUrl: defaultUrl });
      }
    } else {
      localStorage.setItem(STORAGE_WS_URL, normalized);
      if (activeProfile === 'remote') {
        localStorage.setItem(STORAGE_REMOTE_URL, normalized);
        set({ serverUrl: normalized, remoteUrl: normalized });
      } else {
        localStorage.setItem(STORAGE_LOCAL_URL, normalized);
        set({ serverUrl: normalized, localUrl: normalized });
      }
    }
  },

  setLocalUrl: (url) => {
    const normalized = deriveWsUrl(url);
    if (normalized) {
      localStorage.setItem(STORAGE_LOCAL_URL, normalized);
    } else {
      localStorage.removeItem(STORAGE_LOCAL_URL);
    }
    set((state) => ({
      localUrl: normalized || getDefaultServerUrl(),
      serverUrl: state.activeProfile === 'local' ? (normalized || getDefaultServerUrl()) : state.serverUrl
    }));
  },

  setRemoteUrl: (url) => {
    const trimmed = url.trim();
    const normalized = trimmed ? deriveWsUrl(trimmed) : '';
    if (normalized) {
      localStorage.setItem(STORAGE_REMOTE_URL, normalized);
    } else {
      localStorage.removeItem(STORAGE_REMOTE_URL);
    }
    set((state) => ({
      remoteUrl: normalized,
      serverUrl: state.activeProfile === 'remote' && normalized ? normalized : state.serverUrl
    }));
  },

  switchProfile: (profile, opts) => {
    const state = get();
    const targetUrl = profile === 'remote' ? state.remoteUrl : state.localUrl;
    const resolved = targetUrl || getDefaultServerUrl();
    localStorage.setItem(STORAGE_ACTIVE_PROFILE, profile);
    set({
      activeProfile: profile,
      serverUrl: resolved,
      reconnectAttempts: 0,
      profileFallbackUsed: opts?.markFallback ? true : false
    });
    return resolved;
  },

  resetServerUrl: () => {
    const defaultUrl = getDefaultServerUrl();
    const isRemote = isTailscaleHost(window.location.hostname || '');
    localStorage.removeItem(STORAGE_WS_URL);
    localStorage.removeItem(STORAGE_LOCAL_URL);
    if (isRemote) {
      localStorage.setItem(STORAGE_ACTIVE_PROFILE, 'remote');
      set({ serverUrl: defaultUrl, remoteUrl: defaultUrl, activeProfile: 'remote', profileFallbackUsed: false });
    } else {
      localStorage.setItem(STORAGE_ACTIVE_PROFILE, 'local');
      set({ serverUrl: defaultUrl, localUrl: defaultUrl, activeProfile: 'local', profileFallbackUsed: false });
    }
  },

  fetchHealthInfo: async () => {
    try {
      const res = await fetch('/api/health', { cache: 'no-store' });
      if (!res.ok) return;
      const data = (await res.json()) as HealthResponse;

      const updates: Partial<ConnectionState> = {};

      if (data.remoteUrl && typeof data.remoteUrl === 'string') {
        const remoteWs = deriveWsUrl(data.remoteUrl);
        if (remoteWs) {
          localStorage.setItem(STORAGE_REMOTE_URL, remoteWs);
          updates.remoteUrl = remoteWs;
        }
      }

      if (data.permanentUrl && typeof data.permanentUrl === 'string' && !localStorage.getItem(STORAGE_LOCAL_URL)) {
        const localWs = deriveWsUrl(data.permanentUrl);
        if (localWs) {
          updates.localUrl = localWs;
        }
      }

      if (data.macAddress && typeof data.macAddress === 'string') {
        localStorage.setItem(STORAGE_MAC, data.macAddress);
        updates.macAddress = data.macAddress;
      }

      if (Object.keys(updates).length > 0) {
        set(updates);
      }

      // Only adopt server language if user hasn't explicitly chosen a language on this device
      if (data.language && (data.language === 'tr' || data.language === 'en')) {
        if (!localStorage.getItem('remote_suite_lang')) {
          useLanguageStore.getState().setLanguage(data.language, false);
        }
      }
    } catch {
      // Non-fatal: health discovery fails silently when offline
    }
  },

  setLatency: (latency) => set({ latency }),
  setServerInfo: (serverInfo) => set({ serverInfo }),
  setLastHeartbeat: (lastHeartbeat) => set({ lastHeartbeat }),
  incrementReconnectAttempts: () => set((state) => ({ reconnectAttempts: state.reconnectAttempts + 1 })),
  resetReconnectAttempts: () => set({ reconnectAttempts: 0 }),

  addLog: (level, message) => set((state) => {
    const entry: LogEntry = {
      id: crypto.randomUUID ? crypto.randomUUID().substring(0, 8) : Math.random().toString(36).substring(2, 9),
      time: new Date().toLocaleTimeString(),
      level,
      message
    };
    return {
      logs: [entry, ...state.logs].slice(0, 50)
    };
  }),
  clearLogs: () => set({ logs: [] }),

  setAuthToken: (token) => {
    if (token) {
      localStorage.setItem('remote_suite_auth_token', token);
      set({ authToken: token });
    } else {
      localStorage.removeItem('remote_suite_auth_token');
      set({ authToken: '', isAuthenticating: false, isAuthenticated: false, deviceId: null, capabilities: [] });
    }
  },

  setAuthenticating: (isAuthenticating) => set({ isAuthenticating }),

  setAuthenticated: (isAuth, caps, deviceId, deviceName) => {
    set((state) => ({
      isAuthenticating: false,
      isAuthenticated: isAuth,
      capabilities: caps || [],
      deviceId: deviceId || null,
      deviceName: deviceName || null,
      authError: isAuth ? null : state.authError
    }));
  },

  setAuthError: (err) => set({ authError: err }),

  clearAuth: () => {
    localStorage.removeItem('remote_suite_auth_token');
    set({
      authToken: '',
      isAuthenticating: false,
      isAuthenticated: false,
      deviceId: null,
      deviceName: null,
      capabilities: [],
      authError: null
    });
  },

  revokeAllSessions: () => {
    import('../protocol/wsClient').then(({ wsClient }) => {
      if (wsClient.isConnected()) {
        wsClient.send('command', 'auth.revokeAll', {});
      }
      window.setTimeout(() => {
        get().clearAuth();
        wsClient.disconnect();
      }, 150);
    }).catch(() => {
      get().clearAuth();
    });
  },

  setPendingPairPin: (pendingPairPin) => set({ pendingPairPin }),
  setAutoPairAttempted: (autoPairAttempted) => set({ autoPairAttempted })
}));
