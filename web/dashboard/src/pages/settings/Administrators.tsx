import { UserPlus } from 'lucide-react';
import { useState, type FormEvent } from 'react';
import { api, type AdminUser } from '../../api';
import { ago, dateTime } from '../../format';
import { useApi } from '../../hooks';
import { Badge } from '../../ui/Badge';
import { Button } from '../../ui/Button';
import { ConfirmDialog, Dialog } from '../../ui/Dialog';
import { Field, Input } from '../../ui/Field';
import { Panel, TableScroll } from '../../ui/Panel';
import { Alert, ErrorState, Loading } from '../../ui/States';
import { toast } from '../../ui/Toaster';
import { MIN_PASSWORD_LENGTH } from './ChangePassword';

export function Administrators({ username }: { username: string }) {
  const users = useApi<AdminUser[]>('users');
  const [adding, setAdding] = useState(false);
  return (
    <Panel
      title="Administrators"
      description="Dashboard administrators can manage monitoring settings. Management permissions are assigned separately."
      actions={
        <Button variant="primary" onClick={() => setAdding(true)}>
          <UserPlus aria-hidden="true" />
          Add administrator
        </Button>
      }
    >
      <ErrorState message={users.error} onRetry={users.reload} className="m-4" />
      {!users.data ? (
        !users.error && <Loading />
      ) : (
        <TableScroll label="Administrators">
          <table className="data-table">
            <thead>
              <tr>
                <th scope="col">Username</th>
                <th scope="col">Added</th>
                <th scope="col">Last sign-in</th>
                <th scope="col">
                  <span className="sr-only">Actions</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {users.data.map((u) => (
                <tr key={u.id}>
                  <td className="font-medium">
                    {u.username}
                    {u.username === username && (
                      <Badge tone="info" className="ml-2">
                        You
                      </Badge>
                    )}
                  </td>
                  <td>{dateTime(u.createdAt)}</td>
                  <td>{u.lastLoginAt ? ago(u.lastLoginAt) : 'Never'}</td>
                  <td className="text-right">
                    {u.username !== username && (
                      <ConfirmDialog
                        trigger={
                          <Button size="sm" variant="danger-outline">
                            Remove
                          </Button>
                        }
                        title={`Remove ${u.username}?`}
                        description="Their sessions end and they can no longer sign in. This is recorded in the audit log."
                        confirmLabel="Remove administrator"
                        tone="danger"
                        onConfirm={async () => {
                          await api.del(`users/${u.id}`);
                          toast.success(`${u.username} removed`);
                          users.reload();
                        }}
                      />
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </TableScroll>
      )}
      {adding && <AddAdministrator onClose={() => setAdding(false)} onAdded={users.reload} />}
    </Panel>
  );
}

function AddAdministrator({ onClose, onAdded }: { onClose: () => void; onAdded: () => void }) {
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');
  const [confirm, setConfirm] = useState('');
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (password !== confirm) {
      setError('The passwords do not match.');
      return;
    }
    setBusy(true);
    setError(undefined);
    try {
      const created = await api.post<{ username: string }>('users', { username, password });
      toast.success(`${created.username} can now sign in`);
      onAdded();
      onClose();
    } catch (x) {
      setError(x instanceof Error ? x.message : String(x));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Dialog open onOpenChange={(open) => !open && onClose()} title="Add an administrator" description="Share the password with them privately; they can change it after signing in.">
      <form onSubmit={submit} className="grid gap-4">
        {error && <Alert tone="danger">{error}</Alert>}
        <Field label="Username" hint="Letters, digits, dots, dashes and underscores.">
          {(p) => <Input {...p} value={username} onChange={(e) => setUsername(e.target.value)} autoComplete="off" autoCapitalize="none" spellCheck={false} required autoFocus />}
        </Field>
        <Field label="Password" hint={`At least ${MIN_PASSWORD_LENGTH} characters.`}>
          {(p) => <Input {...p} type="password" value={password} onChange={(e) => setPassword(e.target.value)} autoComplete="new-password" minLength={MIN_PASSWORD_LENGTH} required />}
        </Field>
        <Field label="Repeat password">{(p) => <Input {...p} type="password" value={confirm} onChange={(e) => setConfirm(e.target.value)} autoComplete="new-password" minLength={MIN_PASSWORD_LENGTH} required />}</Field>
        <div className="flex justify-end gap-2">
          <Button onClick={onClose}>Cancel</Button>
          <Button type="submit" variant="primary" disabled={busy}>
            {busy ? 'Adding…' : 'Add administrator'}
          </Button>
        </div>
      </form>
    </Dialog>
  );
}
