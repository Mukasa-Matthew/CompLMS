import { useState, type FormEvent } from 'react';
import { api, ApiError } from '../api';
import { Brand } from '../layout/Brand';
import { Button } from '../ui/Button';
import { Field, Input } from '../ui/Field';
import { Alert } from '../ui/States';

export function Login({ onLogin }: { onLogin: (username: string) => void }) {
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setError(undefined);
    try {
      const result = await api.post<{ username: string }>('auth/login', { username, password });
      onLogin(result.username);
    } catch (err) {
      setError(
        err instanceof ApiError && err.status === 401
          ? 'Wrong username or password.'
          : err instanceof ApiError && err.status === 429
            ? 'Too many attempts. Wait a minute and try again.'
            : 'Could not reach the server. Check your connection and try again.',
      );
      setPassword('');
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="grid min-h-dvh lg:grid-cols-[minmax(22rem,40%)_1fr]">
      <header className="flex flex-col justify-between gap-10 bg-navy px-8 py-10 sm:px-12 lg:py-14">
        <Brand size="login" />
        <p className="max-w-[36ch] text-sm text-navy-ink">Status, hardware and software inventory for every computer in the university's labs.</p>
      </header>
      <main className="grid place-items-center px-6 py-12">
        <form onSubmit={submit} className="grid w-full max-w-sm gap-5" aria-labelledby="sign-in-title">
          <div>
            <h1 id="sign-in-title" className="text-2xl font-semibold tracking-[-0.01em]">
              Sign in
            </h1>
            <p className="mt-1 text-sm text-ink">Use your LabMonitor administrator account.</p>
          </div>
          {error && <Alert tone="danger">{error}</Alert>}
          <Field label="Username">{(p) => <Input {...p} value={username} onChange={(e) => setUsername(e.target.value)} autoComplete="username" autoCapitalize="none" spellCheck={false} autoFocus required />}</Field>
          <Field label="Password">{(p) => <Input {...p} type="password" value={password} onChange={(e) => setPassword(e.target.value)} autoComplete="current-password" required />}</Field>
          <Button type="submit" variant="primary" disabled={busy} className="w-full">
            {busy ? 'Signing in…' : 'Sign in'}
          </Button>
        </form>
      </main>
    </div>
  );
}
