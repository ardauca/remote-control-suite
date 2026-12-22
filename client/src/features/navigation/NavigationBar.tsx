import React from 'react';
import { Keyboard, LayoutGrid, Monitor, MousePointer, Wrench } from 'lucide-react';
import { useTranslation } from '../../i18n/useTranslation';

export type TabType = 'remote' | 'keyboard' | 'screen' | 'media' | 'more';

interface NavigationBarProps {
  activeTab: TabType;
  onTabChange: (tab: TabType) => void;
}

export const NavigationBar: React.FC<NavigationBarProps> = ({ activeTab, onTabChange }) => {
  const { t } = useTranslation();

  const tabs = [
    { id: 'remote' as TabType, label: t('nav.touchpad'), icon: MousePointer },
    { id: 'screen' as TabType, label: t('nav.screen'), icon: Monitor },
    { id: 'keyboard' as TabType, label: t('nav.keyboard'), icon: Keyboard },
    { id: 'media' as TabType, label: t('nav.media'), icon: LayoutGrid },
    { id: 'more' as TabType, label: t('nav.more'), icon: Wrench },
  ];

  const handleSelectTab = (id: TabType) => {
    if ('vibrate' in navigator) {
      navigator.vibrate(8);
    }
    onTabChange(id);
  };

  return (
    <nav className="shrink-0 bg-dark-900/95 backdrop-blur-2xl border-t border-slate-800/80 safe-bottom z-30" aria-label={t('nav.mainAria')}>
      <div className="flex items-center justify-around px-2 py-1.5 max-w-md mx-auto">
        {tabs.map((tab) => {
          const Icon = tab.icon;
          const isActive = activeTab === tab.id;
          return (
            <button
              key={tab.id}
              type="button"
              onClick={() => handleSelectTab(tab.id)}
              aria-label={tab.label}
              aria-current={isActive ? 'page' : undefined}
              aria-pressed={isActive}
              className={`flex flex-col items-center justify-center min-w-0 flex-1 py-1 px-0.5 rounded-2xl transition-all duration-150 active:scale-95 ${
                isActive
                  ? 'text-brand-400 font-semibold bg-brand-500/15 shadow-sm shadow-brand-500/10 border border-brand-500/25'
                  : 'text-slate-400 hover:text-slate-200 font-normal hover:bg-slate-800/40'
              }`}
            >
              <Icon className={`w-5 h-5 mb-0.5 transition-transform ${isActive ? 'scale-110 text-brand-400' : ''}`} />
              <span className="text-[9px] tracking-tight truncate max-w-full">{tab.label}</span>
            </button>
          );
        })}
      </div>
    </nav>
  );
};
