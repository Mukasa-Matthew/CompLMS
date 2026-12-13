import { useState, type FormEvent } from 'react';
import { api, ApiError } from '../api';
import { Panel } from '../components/common';

const MIN_LENGTH = 12;

/** Lets the signed-in administrator replace their own password. Other signed-in sessions are signed out by the server. */
export function ChangePassword({ username }: { username: string }) {
  const [current, setCurrent] = useState('');
  const [next, setNext] = useState('');
  const [confirm, setConfirm] = useState('');
  const [error, setError] = useState<string>();
  const [done, setDone] = useState(false);
  const [busy, setBusy] = useState(false);

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    setDone(false);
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
      setDone(true);
    } catch (x) {
      setError(x instanceof ApiError || x instanceof Error ? x.message : String(x));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Panel title="Change your password" className="mt">
      <form className="panel-body form-stack" onSubmit={submit}>
        <p className="muted">
          Use at least {MIN_LENGTH} characters. Changing it signs you out everywhere else.
        </p>
        {error && <div className="alert error" role="alert">{error}</div>}
        {done && <div className="alert success" role="status">Password changed.</div>}
        {/* Lets password managers know which account this password belongs to. */}
        <input type="text" name="username" autoComplete="username" value={username} readOnly hidden />
        <div className="form-row">
          <label className="field">
            Current password
            <input type="password" value={current} onChange={(e) => setCurrent(e.target.value)} autoComplete="current-password" required />
          </label>
          <label className="field">
            New password
            <input type="password" value={next} onChange={(e) => setNext(e.target.value)} autoComplete="new-password" minLength={MIN_LENGTH} required />
          </label>
          <label className="field">
            Repeat new password
            <input type="password" value={confirm} onChange={(e) => setConfirm(e.target.value)} autoComplete="new-password" minLength={MIN_LENGTH} required />
          </label>
          <button className="primary" disabled={busy}>
            {busy ? 'Changing…' : 'Change password'}
          </button>
        </div>
      </form>
    </Panel>
  );
}
