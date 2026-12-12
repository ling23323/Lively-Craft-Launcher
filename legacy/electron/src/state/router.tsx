import React, { createContext, useCallback, useContext, useEffect, useMemo, useState } from 'react';

export type PageId = 'home' | 'instances' | 'download' | 'resources' | 'servers' | 'accounts' | 'settings' | 'config';

export interface Route {
  page: PageId;
  instanceId?: string;
  tab?: string;
}

interface RouterValue {
  route: Route;
  navigate: (page: PageId, extra?: Omit<Route, 'page'>) => void;
  history: PageId[];
}

const Ctx = createContext<RouterValue | null>(null);
const KNOWN: PageId[] = ['home', 'instances', 'download', 'resources', 'servers', 'accounts', 'settings', 'config'];

export function useRouter(): RouterValue {
  const v = useContext(Ctx);
  if (!v) throw new Error('useRouter outside provider');
  return v;
}

function parseHash(): Route {
  const raw = location.hash.replace(/^#\/?/, '');
  const [pathPart, queryPart = ''] = raw.split('?');
  const [page] = pathPart.split('/');
  const params = new URLSearchParams(queryPart);
  return {
    page: (KNOWN.includes(page as PageId) ? page : 'home') as PageId,
    instanceId: params.get('instance') ?? undefined,
    tab: params.get('tab') ?? undefined,
  };
}

export function RouterProvider({ children }: { children: React.ReactNode }) {
  const [route, setRoute] = useState<Route>(() => parseHash());
  const [history, setHistory] = useState<PageId[]>([route.page]);

  useEffect(() => {
    const onHash = () => setRoute(parseHash());
    window.addEventListener('hashchange', onHash);
    return () => window.removeEventListener('hashchange', onHash);
  }, []);

  const navigate = useCallback((page: PageId, extra?: Omit<Route, 'page'>) => {
    const params = new URLSearchParams();
    if (extra?.instanceId) params.set('instance', extra.instanceId);
    if (extra?.tab) params.set('tab', extra.tab);
    const qs = params.toString();
    const hash = `#/${page}${qs ? `?${qs}` : ''}`;
    if (location.hash !== hash) location.hash = hash;
    setRoute({ page, ...extra });
    setHistory((h) => (h[h.length - 1] === page ? h : [...h, page].slice(-12)));
    document.querySelector('.page')?.scrollTo({ top: 0 });
  }, []);

  const value = useMemo(() => ({ route, navigate, history }), [route, navigate, history]);
  return <Ctx.Provider value={value}>{children}</Ctx.Provider>;
}
