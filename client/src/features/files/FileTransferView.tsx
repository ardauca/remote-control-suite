import React, { useCallback, useEffect, useRef, useState } from 'react';
import { useConnectionStore } from '../../stores/connectionStore';
import { useTranslation } from '../../i18n/useTranslation';
import {
  FileEntryItem,
  FileListResponse,
  FileRootItem,
  FileRootsResponse,
  FileUploadResponse
} from '../../protocol/protocolTypes';
import {
  Folder,
  File,
  Upload,
  Download,
  RefreshCw,
  ChevronRight,
  ArrowLeft,
  Check,
  AlertCircle
} from 'lucide-react';

function getHttpBaseFromWs(wsUrl: string): string {
  try {
    const parsed = new URL(wsUrl);
    parsed.protocol = parsed.protocol === 'wss:' ? 'https:' : 'http:';
    parsed.pathname = '';
    parsed.search = '';
    parsed.hash = '';
    return parsed.toString().replace(/\/$/, '');
  } catch {
    return window.location.origin;
  }
}

function formatBytes(bytes: number): string {
  if (!Number.isFinite(bytes) || bytes <= 0) return '0 B';
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  if (bytes < 1024 * 1024 * 1024) return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
  return `${(bytes / (1024 * 1024 * 1024)).toFixed(2)} GB`;
}

export const FileTransferView: React.FC = () => {
  const { t } = useTranslation();
  const serverUrl = useConnectionStore((s) => s.serverUrl);
  const authToken = useConnectionStore((s) => s.authToken);
  const isAuthenticated = useConnectionStore((s) => s.isAuthenticated);

  const [roots, setRoots] = useState<FileRootItem[]>([]);
  const [selectedRoot, setSelectedRoot] = useState<string>('');
  const [subPath, setSubPath] = useState<string>('');
  const [entries, setEntries] = useState<FileEntryItem[]>([]);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const [uploadPct, setUploadPct] = useState<number | null>(null);
  const [uploadMsg, setUploadMsg] = useState<{ ok: boolean; text: string } | null>(null);
  const fileInputRef = useRef<HTMLInputElement>(null);

  const baseUrl = getHttpBaseFromWs(serverUrl);

  const fetchDir = useCallback(async (rootId: string, rel: string) => {
    if (!rootId || !authToken) return;
    setLoading(true);
    setError(null);
    try {
      const url = `${baseUrl}/api/files/list?root=${encodeURIComponent(rootId)}&subPath=${encodeURIComponent(rel)}`;
      const res = await fetch(url, {
        headers: { Authorization: `Bearer ${authToken}` }
      });
      if (!res.ok) {
        const txt = await res.text();
        throw new Error(txt || `HTTP ${res.status}`);
      }
      const data = (await res.json()) as FileListResponse;
      setEntries(Array.isArray(data.entries) ? data.entries : []);
      setSubPath(data.subPath ?? rel);
    } catch (err) {
      setError(t('files.loadError', { msg: err instanceof Error ? err.message : String(err) }));
      setEntries([]);
    } finally {
      setLoading(false);
    }
  }, [baseUrl, authToken, t]);

  const fetchRoots = useCallback(async () => {
    if (!authToken) return;
    setError(null);
    try {
      const res = await fetch(`${baseUrl}/api/files/roots`, {
        headers: { Authorization: `Bearer ${authToken}` }
      });
      if (!res.ok) throw new Error(`HTTP ${res.status}`);
      const data = (await res.json()) as FileRootsResponse;
      const list = Array.isArray(data.roots) ? data.roots : [];
      setRoots(list);
      if (list.length > 0) {
        const nextRoot = list.some((r) => r.id === selectedRoot) ? selectedRoot : list[0].id;
        setSelectedRoot(nextRoot);
        fetchDir(nextRoot, nextRoot === selectedRoot ? subPath : '');
      }
    } catch (err) {
      setError(t('files.loadError', { msg: err instanceof Error ? err.message : String(err) }));
    }
  }, [baseUrl, authToken, selectedRoot, subPath, fetchDir, t]);

  useEffect(() => {
    if (isAuthenticated && authToken) {
      fetchRoots();
    }
  }, [isAuthenticated, authToken]); // eslint-disable-line react-hooks/exhaustive-deps

  const handleUploadChange = (e: React.ChangeEvent<HTMLInputElement>) => {
    const files = e.target.files;
    if (!files || files.length === 0 || !authToken) return;

    const formData = new FormData();
    for (let i = 0; i < files.length; i += 1) {
      formData.append('files', files[i]);
    }

    setUploadMsg(null);
    setUploadPct(0);

    const xhr = new XMLHttpRequest();
    xhr.open('POST', `${baseUrl}/api/files/upload`);
    xhr.setRequestHeader('Authorization', `Bearer ${authToken}`);

    xhr.upload.onprogress = (ev) => {
      if (ev.lengthComputable) {
        setUploadPct(Math.round((ev.loaded / ev.total) * 100));
      }
    };

    xhr.onload = () => {
      setUploadPct(null);
      if (fileInputRef.current) fileInputRef.current.value = '';
      if (xhr.status >= 200 && xhr.status < 300) {
        try {
          const res = JSON.parse(xhr.responseText) as FileUploadResponse;
          const count = res.uploaded?.length ?? files.length;
          setUploadMsg({ ok: true, text: t('files.uploadDone', { count }) });
          if (selectedRoot === 'downloads') fetchDir(selectedRoot, subPath);
        } catch {
          setUploadMsg({ ok: true, text: t('files.uploadDone', { count: files.length }) });
        }
      } else {
        setUploadMsg({ ok: false, text: t('files.uploadFail', { msg: `HTTP ${xhr.status}` }) });
      }
    };

    xhr.onerror = () => {
      setUploadPct(null);
      if (fileInputRef.current) fileInputRef.current.value = '';
      setUploadMsg({ ok: false, text: t('files.uploadFail', { msg: 'Network error' }) });
    };

    xhr.send(formData);
  };

  const breadcrumbs = subPath ? subPath.split(/[\\/]/).filter(Boolean) : [];

  const goToBreadcrumb = (index: number) => {
    const next = index < 0 ? '' : breadcrumbs.slice(0, index + 1).join('/');
    fetchDir(selectedRoot, next);
  };

  if (!isAuthenticated || !authToken) {
    return (
      <div className="bg-dark-800/80 rounded-3xl p-6 border border-slate-700/60 text-center text-xs text-slate-400">
        {t('files.authRequired')}
      </div>
    );
  }

  return (
    <div className="w-full space-y-4 pb-16 animate-fadeIn">
      {/* Header */}
      <div className="flex items-center justify-between">
        <div>
          <h2 className="text-lg font-bold text-white">{t('files.title')}</h2>
          <p className="text-xs text-slate-400">{t('files.subtitle')}</p>
        </div>
        <button
          type="button"
          onClick={() => fetchDir(selectedRoot, subPath)}
          aria-label={t('files.refresh')}
          className="p-2 rounded-xl bg-dark-800 hover:bg-dark-700 text-slate-300 border border-slate-700 active:scale-95"
        >
          <RefreshCw className={`w-4 h-4 ${loading ? 'animate-spin' : ''}`} />
        </button>
      </div>

      {/* Upload Card */}
      <div className="bg-dark-800/80 rounded-3xl p-4 border border-slate-700/60 shadow-xl space-y-3">
        <div className="flex items-center gap-2 text-xs font-bold text-slate-200 uppercase tracking-wider">
          <Upload className="w-4 h-4 text-brand-400" />
          <span>{t('files.uploadTitle')}</span>
        </div>

        <input
          ref={fileInputRef}
          type="file"
          multiple
          onChange={handleUploadChange}
          className="hidden"
        />

        <button
          type="button"
          disabled={uploadPct !== null}
          onClick={() => fileInputRef.current?.click()}
          className="w-full py-3 px-4 rounded-2xl bg-gradient-to-r from-brand-600 to-cyan-500 hover:brightness-110 active:scale-[0.98] text-white text-xs font-bold shadow-lg shadow-brand-500/25 flex items-center justify-center gap-2 disabled:opacity-50"
        >
          <Upload className="w-4 h-4" />
          <span>
            {uploadPct !== null ? t('files.uploading', { pct: uploadPct }) : t('files.uploadBtn')}
          </span>
        </button>

        {uploadPct !== null && (
          <div className="w-full h-2 rounded-full bg-dark-900 overflow-hidden border border-slate-700">
            <div
              className="h-full bg-gradient-to-r from-brand-500 to-cyan-400 transition-all duration-150"
              style={{ width: `${uploadPct}%` }}
            />
          </div>
        )}

        {uploadMsg && (
          <div className={`flex items-center gap-1.5 text-xs font-medium ${uploadMsg.ok ? 'text-emerald-400' : 'text-rose-400'}`}>
            {uploadMsg.ok ? <Check className="w-3.5 h-3.5" /> : <AlertCircle className="w-3.5 h-3.5" />}
            <span>{uploadMsg.text}</span>
          </div>
        )}

        <p className="text-[10px] text-slate-500">{t('files.uploadHint')}</p>
      </div>

      {/* Browse & Download Card */}
      <div className="bg-dark-800/80 rounded-3xl p-4 border border-slate-700/60 shadow-xl space-y-3">
        <div className="flex items-center gap-2 text-xs font-bold text-slate-200 uppercase tracking-wider">
          <Folder className="w-4 h-4 text-amber-400" />
          <span>{t('files.browseTitle')}</span>
        </div>

        {/* Root chips */}
        {roots.length > 0 && (
          <div className="flex flex-wrap gap-1.5">
            {roots.map((r) => (
              <button
                key={r.id}
                type="button"
                onClick={() => {
                  setSelectedRoot(r.id);
                  fetchDir(r.id, '');
                }}
                className={`px-3 py-1.5 rounded-xl text-xs font-semibold border transition-colors ${
                  selectedRoot === r.id
                    ? 'bg-brand-500 text-white border-brand-400'
                    : 'bg-dark-900 text-slate-300 border-slate-700 hover:text-white'
                }`}
              >
                {r.label}
              </button>
            ))}
          </div>
        )}

        {/* Breadcrumb */}
        {selectedRoot && (
          <div className="flex items-center gap-1 text-[11px] text-slate-400 overflow-x-auto pb-1">
            <button
              type="button"
              onClick={() => goToBreadcrumb(-1)}
              className="px-2 py-0.5 rounded-lg bg-dark-900 border border-slate-700 text-slate-200 shrink-0"
            >
              {t('files.rootHome')}
            </button>
            {breadcrumbs.map((seg, i) => (
              <React.Fragment key={`${seg}-${i}`}>
                <ChevronRight className="w-3 h-3 text-slate-600 shrink-0" />
                <button
                  type="button"
                  onClick={() => goToBreadcrumb(i)}
                  className="px-2 py-0.5 rounded-lg bg-dark-900 border border-slate-700 text-slate-200 shrink-0 max-w-[140px] truncate"
                >
                  {seg}
                </button>
              </React.Fragment>
            ))}
          </div>
        )}

        {error && (
          <div className="p-3 rounded-xl bg-rose-500/10 border border-rose-500/30 text-xs text-rose-300 flex items-center gap-2">
            <AlertCircle className="w-4 h-4 shrink-0" />
            <span className="break-all">{error}</span>
          </div>
        )}

        {/* Back row */}
        {breadcrumbs.length > 0 && (
          <button
            type="button"
            onClick={() => goToBreadcrumb(breadcrumbs.length - 2)}
            className="w-full py-2 px-3 rounded-xl bg-dark-900/70 border border-slate-700/70 text-xs text-slate-300 flex items-center gap-2 hover:bg-slate-800"
          >
            <ArrowLeft className="w-3.5 h-3.5" />
            <span>..</span>
          </button>
        )}

        {/* Entry list */}
        {entries.length === 0 && !loading && !error ? (
          <div className="py-6 text-center text-xs text-slate-500">{t('files.emptyDir')}</div>
        ) : (
          <div className="space-y-1.5">
            {entries.map((entry) => {
              if (entry.isDir) {
                return (
                  <button
                    key={entry.relPath}
                    type="button"
                    onClick={() => fetchDir(selectedRoot, entry.relPath)}
                    className="w-full p-2.5 rounded-xl bg-dark-900/80 hover:bg-slate-800 border border-slate-700/60 flex items-center justify-between gap-2 text-left transition-colors"
                  >
                    <div className="flex items-center gap-2.5 min-w-0">
                      <Folder className="w-4 h-4 text-amber-400 shrink-0" />
                      <span className="text-xs font-semibold text-slate-100 truncate">{entry.name}</span>
                    </div>
                    <ChevronRight className="w-4 h-4 text-slate-500 shrink-0" />
                  </button>
                );
              }

              const downloadUrl = `${baseUrl}/api/files/download?root=${encodeURIComponent(selectedRoot)}&subPath=${encodeURIComponent(entry.relPath)}&token=${encodeURIComponent(authToken)}`;
              return (
                <a
                  key={entry.relPath}
                  href={downloadUrl}
                  target="_blank"
                  rel="noopener noreferrer"
                  className="w-full p-2.5 rounded-xl bg-dark-900/80 hover:bg-slate-800 border border-slate-700/60 flex items-center justify-between gap-2 transition-colors"
                >
                  <div className="flex items-center gap-2.5 min-w-0">
                    <File className="w-4 h-4 text-cyan-400 shrink-0" />
                    <div className="min-w-0">
                      <div className="text-xs font-medium text-slate-100 truncate">{entry.name}</div>
                      <div className="text-[10px] text-slate-500 font-mono">{formatBytes(entry.sizeBytes)}</div>
                    </div>
                  </div>
                  <span className="inline-flex items-center gap-1 px-2 py-1 rounded-lg bg-brand-500/15 text-brand-300 text-[10px] font-semibold shrink-0">
                    <Download className="w-3 h-3" />
                    {t('files.download')}
                  </span>
                </a>
              );
            })}
          </div>
        )}
      </div>
    </div>
  );
};
