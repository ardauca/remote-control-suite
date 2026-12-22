import { useCallback } from 'react';
import { create } from 'zustand';
import { Language, TranslationKey, translations } from './translations';

const LANG_STORAGE_KEY = 'remote_suite_lang';

function readInitialLanguage(): Language {
  try {
    const saved = localStorage.getItem(LANG_STORAGE_KEY);
    if (saved === 'en' || saved === 'tr') return saved;
  } catch {
    // ignore storage errors
  }
  return 'tr';
}

function applyHtmlLang(lang: Language) {
  if (typeof document !== 'undefined') {
    document.documentElement.lang = lang;
    document.title = lang === 'tr' ? 'Remote Control Suite — Uzaktan Kumanda' : 'Remote Control Suite';
  }
}

const initialLang = readInitialLanguage();
applyHtmlLang(initialLang);

interface LanguageState {
  language: Language;
  setLanguage: (lang: Language, persist?: boolean) => void;
  toggleLanguage: () => void;
}

export const useLanguageStore = create<LanguageState>((set, get) => ({
  language: initialLang,
  setLanguage: (lang, persist = true) => {
    if (persist) {
      try {
        localStorage.setItem(LANG_STORAGE_KEY, lang);
      } catch {
        // ignore
      }
    }
    applyHtmlLang(lang);
    set({ language: lang });
  },
  toggleLanguage: () => {
    const next: Language = get().language === 'tr' ? 'en' : 'tr';
    get().setLanguage(next, true);
  }
}));

export function translate(lang: Language, key: TranslationKey, vars?: Record<string, string | number>): string {
  const dict = translations[lang] as Record<TranslationKey, string>;
  let text = dict[key] ?? translations.tr[key] ?? key;
  if (vars) {
    for (const [k, v] of Object.entries(vars)) {
      text = text.replace(new RegExp(`\\{${k}\\}`, 'g'), String(v));
    }
  }
  return text;
}

export function useTranslation() {
  const language = useLanguageStore((s) => s.language);
  const setLanguage = useLanguageStore((s) => s.setLanguage);
  const toggleLanguage = useLanguageStore((s) => s.toggleLanguage);

  const t = useCallback(
    (key: TranslationKey, vars?: Record<string, string | number>) => translate(language, key, vars),
    [language]
  );

  return { t, language, setLanguage, toggleLanguage };
}
