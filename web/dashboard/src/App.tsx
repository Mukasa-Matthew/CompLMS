import { lazy, Suspense, useCallback, useEffect, useState } from 'react';
import { api, setUnauthorizedHandler } from './api';
import { AppShell, navItems } from './layout/AppShell';
import { Devices } from './pages/Devices';
import { Login } from './pages/Login';
import { Overview } from './pages/Overview';
import { useRoute } from './router';
import { Loading } from './ui/States';
import { Toaster } from './ui/Toaster';
import { PageErrorBoundary } from './ui/PageErrorBoundary';

// Less-used pages load on first visit, keeping the first download small.
const DeviceDetail = lazy(() => import('./pages/DeviceDetail').then((m) => ({ default: m.DeviceDetail })));
const Changes = lazy(() => import('./pages/Changes').then((m) => ({ default: m.Changes })));
const Software = lazy(() => import('./pages/Software').then((m) => ({ default: m.Software })));
const SoftwareCatalog = lazy(() => import('./pages/SoftwareCatalog').then((m) => ({ default: m.SoftwareCatalog })));
const PackageDetails = lazy(() => import('./pages/PackageDetails').then((m) => ({ default: m.PackageDetails })));
const Packages = lazy(() => import('./pages/Packages').then((m) => ({ default: m.Packages })));
const PackagePage = lazy(() => import('./pages/PackagePage').then((m) => ({ default: m.PackagePage })));
const Settings = lazy(() => import('./pages/Settings').then((m) => ({ default: m.Settings })));

type Session = { state: 'checking' } | { state: 'signed-out' } | { state: 'signed-in'; username: string };

export function App() {
  const [session, setSession] = useState<Session>({ state: 'checking' });
  const route = useRoute();

  useEffect(() => {
    setUnauthorizedHandler(() => setSession({ state: 'signed-out' }));
    api
      .get<{ username: string }>('auth/me')
      .then((me) => setSession({ state: 'signed-in', username: me.username }))
      .catch(() => setSession({ state: 'signed-out' }));
  }, []);

  const logout = useCallback(async () => {
    try {
      await api.post('auth/logout');
    } finally {
      setSession({ state: 'signed-out' });
    }
  }, []);

  if (session.state === 'checking') return <Loading className="mx-auto mt-24 max-w-md" />;
  if (session.state === 'signed-out')
    return (
      <>
        <Login onLogin={(username) => setSession({ state: 'signed-in', username })} />
        <Toaster />
      </>
    );

  const [first = 'overview', id, tab] = route;
  const section = navItems.some((n) => n.key === first) ? first : 'overview';
  let page;
  switch (section) {
    case 'devices':
      page = id ? <DeviceDetail key={id} id={id} tab={tab ?? 'summary'} /> : <Devices />;
      break;
    case 'changes':
      page = <Changes />;
      break;
    case 'software':
      page = id === 'catalog' ? (tab ? <PackageDetails key={tab} id={tab} /> : <SoftwareCatalog />)
        : id === 'packages' ? (tab ? <PackagePage key={tab} id={tab} /> : <Packages />)
        : <Software />;
      break;
    case 'settings':
      page = <Settings username={session.username} tab={id} />;
      break;
    default:
      page = <Overview />;
  }

  const title = navItems.find((n) => n.key === section)?.label ?? 'Overview';
  return (
    <>
      <AppShell section={section} title={title} username={session.username} onLogout={logout}>
        <PageErrorBoundary key={route.join('/')}>
          <Suspense fallback={<Loading rows={6} />}>{page}</Suspense>
        </PageErrorBoundary>
      </AppShell>
      <Toaster />
    </>
  );
}
