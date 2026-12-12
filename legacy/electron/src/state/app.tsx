import React, { createContext, useCallback, useContext, useEffect, useMemo, useState } from 'react';
import type {
  Account,
  AppBootstrap,
  Instance,
  JavaRuntime,
  NewsItem,
  PlayStats,
  ServerEntry,
  Settings,
  SkinRecord,
} from '../shared/types';
import { api } from '../components/ui';

export interface AppStore {
  ready: boolean;
  version: string;
  dataDir: string;
  instances: Instance[];
  accounts: Account[];
  servers: ServerEntry[];
  skins: SkinRecord[];
  settings: Settings;
  news: NewsItem[];
  stats: PlayStats;
  java: JavaRuntime[];
  activeInstanceId?: string;
  activeAccountId?: string;
  activeInstance?: Instance;
  activeAccount?: Account;
  isMock: boolean;

  setActiveInstance(id: string): void;
  setActiveAccount(id: string): void;
  setInstances: React.Dispatch<React.SetStateAction<Instance[]>>;
  patchInstance(id: string, patch: Partial<Instance>): void;
  setAccounts: React.Dispatch<React.SetStateAction<Account[]>>;
  setSkins: React.Dispatch<React.SetStateAction<SkinRecord[]>>;
  setServers: React.Dispatch<React.SetStateAction<ServerEntry[]>>;
  saveSettings(patch: Partial<Settings>): Promise<void>;
  theme(next: Settings['theme']): void;
}

const Ctx = createContext<AppStore | null>(null);

export function useApp(): AppStore {
  const v = useContext(Ctx);
  if (!v) throw new Error('useApp must be used inside <AppStoreProvider>');
  return v;
}

function applyTheme(theme: Settings['theme']) {
  const prefersDark = window.matchMedia?.('(prefers-color-scheme: dark)').matches ?? true;
  const resolved = theme === 'system' ? (prefersDark ? 'dark' : 'light') : theme;
  document.documentElement.dataset.theme = resolved;
}

export function AppStoreProvider({ children }: { children: React.ReactNode }) {
  const [boot, setBoot] = useState<AppBootstrap | null>(null);
  const [instances, setInstances] = useState<Instance[]>([]);
  const [accounts, setAccounts] = useState<Account[]>([]);
  const [servers, setServers] = useState<ServerEntry[]>([]);
  const [skins, setSkins] = useState<SkinRecord[]>([]);
  const [settings, setSettings] = useState<Settings | null>(null);
  const [activeInstanceId, setActiveInstanceId] = useState<string>();
  const [activeAccountId, setActiveAccountId] = useState<string>();

  useEffect(() => {
    let alive = true;
    api.bootstrap().then((b) => {
      if (!alive) return;
      setBoot(b);
      setInstances(b.instances);
      setAccounts(b.accounts);
      setServers(b.servers);
      setSkins(b.skins);
      const forcedTheme = new URLSearchParams(location.search).get('theme');
      setSettings(
        forcedTheme === 'light' || forcedTheme === 'dark' ? { ...b.settings, theme: forcedTheme } : b.settings
      );
      setActiveInstanceId(b.activeInstanceId ?? b.instances[0]?.id);
      setActiveAccountId(b.activeAccountId ?? b.accounts[0]?.id);
      applyTheme(forcedTheme === 'light' || forcedTheme === 'dark' ? forcedTheme : b.settings.theme);
    });
    return () => {
      alive = false;
    };
  }, []);

  useEffect(() => {
    if (!settings) return;
    const mq = window.matchMedia?.('(prefers-color-scheme: dark)');
    if (settings.theme !== 'system' || !mq) {
      applyTheme(settings.theme);
      return;
    }
    applyTheme('system');
    const onChange = () => applyTheme('system');
    mq.addEventListener('change', onChange);
    return () => mq.removeEventListener('change', onChange);
  }, [settings?.theme]);

  const saveSettings = useCallback(async (patch: Partial<Settings>) => {
    const next = await api.settings.save(patch);
    setSettings(next);
    if (patch.theme) applyTheme(patch.theme);
  }, []);

  const patchInstance = useCallback((id: string, patch: Partial<Instance>) => {
    setInstances((prev) => prev.map((i) => (i.id === id ? { ...i, ...patch } : i)));
  }, []);

  const value = useMemo<AppStore | null>(() => {
    if (!boot || !settings) return null;
    return {
      ready: true,
      version: boot.version,
      dataDir: boot.dataDir,
      instances,
      accounts,
      servers,
      skins,
      settings,
      news: boot.news,
      stats: boot.stats,
      java: boot.javaRuntimes,
      activeInstanceId,
      activeAccountId,
      activeInstance: instances.find((i) => i.id === activeInstanceId) ?? instances[0],
      activeAccount: accounts.find((a) => a.id === activeAccountId) ?? accounts[0],
      isMock: !(globalThis as unknown as { lcl?: unknown }).lcl,
      setActiveInstance: (id: string) => {
        setActiveInstanceId(id);
      },
      setActiveAccount: (id: string) => {
        setActiveAccountId(id);
        void api.accounts.setActive(id);
      },
      setInstances,
      patchInstance,
      setAccounts,
      setSkins,
      setServers,
      saveSettings,
      theme: (t) => void saveSettings({ theme: t }),
    };
  }, [boot, settings, instances, accounts, servers, skins, activeInstanceId, activeAccountId, patchInstance, saveSettings]);

  if (!value) return <Splash />;
  return <Ctx.Provider value={value}>{children}</Ctx.Provider>;
}

function Splash() {
  return (
    <div style={{ height: '100%', display: 'grid', placeItems: 'center', background: 'var(--bg)' }}>
      <div style={{ textAlign: 'center' }}>
        <div
          style={{
            width: 64,
            height: 64,
            margin: '0 auto 16px',
            borderRadius: 18,
            background: 'linear-gradient(140deg, #ff9a4d, #f2541b)',
            display: 'grid',
            placeItems: 'center',
            boxShadow: '0 20px 40px -18px rgba(255,122,47,.9)',
          }}
        >
          <svg width="34" height="34" viewBox="0 0 24 24" fill="none" stroke="#fff" strokeWidth="1.5">
            <path d="M12 2.6 21 7.3v9.4L12 21.4 3 16.7V7.3L12 2.6Z" />
            <path d="M3.2 7.4 12 12l8.8-4.6M12 12v9.2" />
          </svg>
        </div>
        <div style={{ fontWeight: 700, letterSpacing: 1 }}>Lively Craft Launcher</div>
        <div className="muted" style={{ fontSize: 12, marginTop: 6 }}>正在准备你的世界…</div>
      </div>
    </div>
  );
}
