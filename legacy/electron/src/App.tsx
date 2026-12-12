import React from 'react';
import { AppStoreProvider } from './state/app';
import { RouterProvider, useRouter } from './state/router';
import { DialogProvider } from './components/dialogs';
import { resolveActive, StatusBar, SubNav, TitleBar, TopNav } from './components/shell';
import { ToastProvider } from './components/ui';
import { HomePage } from './pages/HomePage';
import { InstancesPage } from './pages/InstancesPage';
import { DownloadPage } from './pages/DownloadPage';
import { ResourcesPage } from './pages/ResourcesPage';
import { ServersPage } from './pages/ServersPage';
import { AccountsPage } from './pages/AccountsPage';
import { SettingsPage } from './pages/SettingsPage';
import { ConfigPage } from './pages/ConfigPage';

function RouteView() {
  const { route } = useRouter();
  switch (route.page) {
    case 'instances':
      return <InstancesPage instanceId={route.instanceId} tab={route.tab} />;
    case 'download':
      return <DownloadPage tab={route.tab} />;
    case 'resources':
      return <ResourcesPage tab={route.tab} />;
    case 'servers':
      return <ServersPage tab={route.tab} />;
    case 'accounts':
      return <AccountsPage tab={route.tab} />;
    case 'settings':
      return <SettingsPage tab={route.tab} />;
    case 'config':
      return <ConfigPage instanceId={route.instanceId} />;
    default:
      return <HomePage />;
  }
}

function Shell() {
  const { route } = useRouter();
  const active = resolveActive(route);
  const hasSubs = !!active.entry?.subs;
  return (
    <div className="app-shell">
      <TitleBar />
      <TopNav />
      <div className="app-body">
        {hasSubs && <SubNav />}
        <main className="app-content">
          <RouteView />
        </main>
      </div>
      <StatusBar />
    </div>
  );
}

export function App() {
  return (
    <ToastProvider>
      <AppStoreProvider>
        <RouterProvider>
          <DialogProvider>
            <Shell />
          </DialogProvider>
        </RouterProvider>
      </AppStoreProvider>
    </ToastProvider>
  );
}
