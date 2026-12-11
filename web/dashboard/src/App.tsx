import { useCallback, useEffect, useState } from 'react';
import { api, setUnauthorizedHandler } from './api';
import { AppShell, navItems } from './layout/AppShell';
import { Changes } from './pages/Changes';
import { DeviceDetail } from './pages/DeviceDetail';
import { Devices } from './pages/Devices';
import { Login } from './pages/Login';
import { Overview } from './pages/Overview';
import { Settings } from './pages/Settings';
import { Software } from './pages/Software';
import { useRoute } from './router';
import { Loading } from './ui/States';
import { Toaster } from './ui/Toaster';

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
      page = <Software />;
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
        {page}
      </AppShell>
      <Toaster />
    </>
  );
}
