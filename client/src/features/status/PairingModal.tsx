import React, { useState } from 'react';
import { useConnectionStore } from '../../stores/connectionStore';
import { wsClient } from '../../protocol/wsClient';
import { useTranslation } from '../../i18n/useTranslation';
import { ShieldCheck, ShieldAlert, KeyRound, Smartphone, X, QrCode } from 'lucide-react';

interface PairingModalProps {
  isOpen: boolean;
  onClose: () => void;
}

function formatPin(digits: string): string {
  const clean = digits.replace(/\D/g, '').slice(0, 6);
  return clean.length > 3 ? `${clean.slice(0, 3)} ${clean.slice(3)}` : clean;
}

function detectDefaultDeviceLabel(): string {
  if (typeof navigator === 'undefined') return 'Web Client';
  const ua = navigator.userAgent;
  if (/iPhone/i.test(ua)) return 'iPhone';
  if (/iPad/i.test(ua)) return 'iPad';
  if (/Android/i.test(ua)) return 'Android';
  if (/Edg\//i.test(ua)) return 'Edge Client';
  if (/Chrome\//i.test(ua)) return 'Chrome Client';
  if (/Firefox\//i.test(ua)) return 'Firefox Client';
  if (/Safari\//i.test(ua)) return 'Safari Client';
  return 'Web Client';
}

export const PairingModal: React.FC<PairingModalProps> = ({ isOpen, onClose }) => {
  const { t } = useTranslation();
  const {
    status,
    isAuthenticated,
    serverInfo,
    authError,
    pendingPairPin,
    autoPairAttempted,
    setPendingPairPin,
    setAutoPairAttempted
  } = useConnectionStore();

  const [pin, setPin] = useState(() => (pendingPairPin ? formatPin(pendingPairPin) : ''));
  const [deviceLabel, setDeviceLabel] = useState(detectDefaultDeviceLabel);
  const [isSubmitting, setIsSubmitting] = useState(false);
  const [qrAutoSubmitting, setQrAutoSubmitting] = useState(false);

  React.useEffect(() => {
    if (authError) {
      setIsSubmitting(false);
      setQrAutoSubmitting(false);
    } else if (isAuthenticated) {
      setIsSubmitting(false);
      setQrAutoSubmitting(false);
      setPendingPairPin(null);
    }
  }, [authError, isAuthenticated, setPendingPairPin]);

  // Pre-fill and auto-submit once when launched from a QR code (?pair=XXXXXX)
  React.useEffect(() => {
    if (!isOpen || status !== 'connected' || isAuthenticated || !pendingPairPin) return;

    setPin(formatPin(pendingPairPin));

    if (!autoPairAttempted) {
      setAutoPairAttempted(true);
      setIsSubmitting(true);
      setQrAutoSubmitting(true);
      useConnectionStore.getState().setAuthError(null);
      wsClient.pair(pendingPairPin, deviceLabel);
      const timer = window.setTimeout(() => {
        setIsSubmitting(false);
        setQrAutoSubmitting(false);
      }, 35000);
      return () => window.clearTimeout(timer);
    }
  }, [isOpen, status, isAuthenticated, pendingPairPin, autoPairAttempted, deviceLabel, setAutoPairAttempted]);

  React.useEffect(() => {
    if (!isOpen || status !== 'connected') return;
    const handleKeyDown = (event: KeyboardEvent) => {
      if (event.key === 'Escape') {
        setPendingPairPin(null);
        onClose();
      }
    };
    window.addEventListener('keydown', handleKeyDown);
    return () => window.removeEventListener('keydown', handleKeyDown);
  }, [isOpen, status, onClose, setPendingPairPin]);

  // Only display when explicitly opened for an active, unpaired connection.
  if (!isOpen || status !== 'connected') {
    return null;
  }

  const handleClose = () => {
    setPendingPairPin(null);
    onClose();
  };

  const handleSubmit = (e: React.FormEvent) => {
    e.preventDefault();
    const cleanDigits = pin.replace(/\D/g, '');
    if (cleanDigits.length < 6) return;
    setIsSubmitting(true);
    useConnectionStore.getState().setAuthError(null);
    wsClient.pair(cleanDigits, deviceLabel);
    window.setTimeout(() => setIsSubmitting(false), 35000);
  };

  if (isAuthenticated) {
    return null; // Silent when already authenticated
  }

  return (
    <div
      className="fixed inset-0 z-50 flex items-center justify-center p-4 bg-black/75 backdrop-blur-sm animate-fadeIn"
      onMouseDown={(e) => { if (e.target === e.currentTarget) handleClose(); }}
    >
      <div role="dialog" aria-modal="true" aria-labelledby="pairing-title" className="relative w-full max-w-sm bg-dark-900 border border-slate-700/80 rounded-3xl p-6 shadow-2xl space-y-5">
        <button
          type="button"
          onClick={handleClose}
          aria-label={t('pair.closeAria')}
          className="absolute right-4 top-4 rounded-lg p-2 text-slate-400 transition-colors hover:bg-slate-800 hover:text-white"
        >
          <X className="h-4 w-4" />
        </button>
        <div className="text-center space-y-2">
          <div className="w-14 h-14 mx-auto rounded-2xl bg-brand-500/10 border border-brand-500/30 flex items-center justify-center text-brand-400">
            {qrAutoSubmitting ? <QrCode className="w-7 h-7 animate-pulse" /> : <KeyRound className="w-7 h-7" />}
          </div>
          <h2 id="pairing-title" className="text-lg font-bold text-white tracking-tight">
            {t('pair.title', { host: serverInfo ? serverInfo.serverName : t('pair.defaultHost') })}
          </h2>
          <p className="text-xs text-slate-400 px-3">
            {t('pair.desc')}
          </p>
        </div>

        {qrAutoSubmitting && !authError && (
          <div className="flex items-center gap-2 p-3 bg-cyan-500/10 border border-cyan-500/30 rounded-xl text-cyan-200 text-xs">
            <QrCode className="w-4 h-4 shrink-0 animate-pulse" />
            <span>{t('pair.qrAutoStatus')}</span>
          </div>
        )}

        {authError && (
          <div className="flex items-center gap-2 p-3 bg-rose-500/10 border border-rose-500/30 rounded-xl text-rose-300 text-xs">
            <ShieldAlert className="w-4 h-4 shrink-0" />
            <span>{authError}</span>
          </div>
        )}

        <form onSubmit={handleSubmit} noValidate className="space-y-4">
          <div className="space-y-1.5">
            <label htmlFor="pairing-pin" className="text-[11px] font-semibold text-slate-400 uppercase tracking-wider">
              {t('pair.pinLabel')}
            </label>
            <input
              type="text"
              id="pairing-pin"
              name="pairing-pin"
              autoComplete="one-time-code"
              inputMode="numeric"
              pattern="[0-9 ]*"
              maxLength={7}
              value={pin}
              onChange={(e) => {
                setPin(formatPin(e.target.value));
              }}
              placeholder={t('pair.pinPlaceholder')}
              className="w-full py-3 px-4 text-center tracking-[0.3em] font-mono font-bold text-xl bg-dark-800 text-white border border-slate-700 rounded-2xl focus:outline-none focus:border-brand-500 focus:ring-2 focus:ring-brand-500/30"
              autoFocus
            />
          </div>

          <div className="space-y-1.5">
            <label htmlFor="device-name" className="text-[11px] font-semibold text-slate-400 uppercase tracking-wider">
              {t('pair.deviceNameLabel')}
            </label>
            <div className="relative">
              <input
                type="text"
                id="device-name"
                name="device-name"
                value={deviceLabel}
                onChange={(e) => setDeviceLabel(e.target.value)}
                maxLength={30}
                className="w-full py-2.5 px-3 pl-9 text-xs bg-dark-800 text-slate-200 border border-slate-700 rounded-xl focus:outline-none focus:border-brand-500"
              />
              <Smartphone className="w-4 h-4 text-slate-500 absolute left-3 top-3" />
            </div>
          </div>

          <button
            type="submit"
            disabled={pin.replace(/\D/g, '').length < 6 || isSubmitting}
            className="w-full py-3 px-4 rounded-2xl font-bold text-xs bg-gradient-to-r from-brand-600 to-cyan-500 hover:from-brand-500 hover:to-cyan-400 active:scale-95 text-white shadow-lg shadow-brand-500/30 border border-brand-400/30 transition-all disabled:opacity-40 disabled:pointer-events-none"
          >
            {isSubmitting ? t('pair.submitting') : t('pair.submit')}
          </button>
        </form>

        <div className="pt-2 border-t border-slate-800 text-center">
          <p className="text-[11px] text-slate-500 flex items-center justify-center gap-1.5">
            <ShieldCheck className="w-3.5 h-3.5 text-emerald-400" />
            {t('pair.footerNote')}
          </p>
        </div>
      </div>
    </div>
  );
};
