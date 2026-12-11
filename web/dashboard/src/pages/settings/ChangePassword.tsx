import { useState, type FormEvent } from 'react';
import { api } from '../../api';
import { Button } from '../../ui/Button';
import { Field, Input } from '../../ui/Field';
import { Panel } from '../../ui/Panel';
import { Alert } from '../../ui/States';
import { toast } from '../../ui/Toaster';

export const MIN_PASSWORD_LENGTH = 12;

/** Lets the signed-in administrator replace their own password. Other signed-in sessions are signed out by the server. */
export function ChangePassword({ username }: { username: string }) {
  const [current, setCurrent] = useState('');
  const [next, setNext] = useState('');
  const [confirm, setConfirm] = useState('');
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (next !== confirm) {
      setError('The new passwords do not match.');
      return;
    }
    setBusy(true);
    setError(undefined);
    try {
      await api.post('auth/change-password', { currentPassword: current, newPassword: next });
      setCurrent('');
      setNext('');
      setConfirm('');
      toast.success('Password changed. Other sessions were signed out.');
    } catch (x) {
      setError(x instanceof Error ? x.message : String(x));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Panel title="Change your password" description={`Use at least ${MIN_PASSWORD_LENGTH} characters. Changing it signs you out everywhere else.`}>
      <form onSubmit={submit} className="grid max-w-md gap-4 p-4">
        {/* Lets password managers know which account this password belongs to. */}
        <input type="text" name="username" autoComplete="username" value={username} readOnly hidden />
        {error && <Alert tone="danger">{error}</Alert>}
        <Field label="Current password">{(p) => <Input {...p} type="password" value={current} onChange={(e) => setCurrent(e.target.value)} autoComplete="current-password" required />}</Field>
        <Field label="New password">{(p) => <Input {...p} type="password" value={next} onChange={(e) => setNext(e.target.value)} autoComplete="new-password" minLength={MIN_PASSWORD_LENGTH} required />}</Field>
        <Field label="Repeat new password">{(p) => <Input {...p} type="password" value={confirm} onChange={(e) => setConfirm(e.target.value)} autoComplete="new-password" minLength={MIN_PASSWORD_LENGTH} required />}</Field>
        <div>
          <Button type="submit" variant="primary" disabled={busy}>
            {busy ? 'Changing…' : 'Change password'}
          </Button>
        </div>
      </form>
    </Panel>
  );
}
