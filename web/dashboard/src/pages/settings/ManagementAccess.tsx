import { Copy } from 'lucide-react';
import { useState } from 'react';
import { api, type AdminUser } from '../../api';
import { useApi } from '../../hooks';
import { Button } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/Dialog';
import { Field, Select } from '../../ui/Field';
import { Panel, TableScroll } from '../../ui/Panel';
import { Alert, EmptyState, ErrorState, Loading } from '../../ui/States';
import { Badge } from '../../ui/Badge';
import { Facts } from '../../ui/Facts';
import { dateTime } from '../../format';
import { keyStateTone, shortKey, taskStateLabel, taskTypeLabel, type ManagementStatus, type ManagementTask, type SigningKey } from '../../features/management';
import { toast } from '../../ui/Toaster';

type Grant = { userId: string; role: string };
const roles = [
  ['ManagementAdministrator', 'Management administrator'],
  ['ManagementOperator', 'Management operator'],
  ['ManagementAuditor', 'Management auditor'],
  ['SoftwareManager', 'Software manager'],
] as const;

export function ManagementAccess() {
  const grants = useApi<Grant[]>('management/roles');
  const users = useApi<AdminUser[]>('users');
  const [userId, setUserId] = useState('');
  const [role, setRole] = useState<string>(roles[2][0]);
  const [busy, setBusy] = useState(false);
  const selectedUser = userId || users.data?.[0]?.id || '';

  const grant = async () => {
    setBusy(true);
    try {
      await api.post('management/roles/grant', { userId: selectedUser, role });
      toast.success('Management role granted');
      grants.reload();
    } catch (e) { toast.error(e instanceof Error ? e.message : String(e)); }
    finally { setBusy(false); }
  };

  return (
    <div className="grid gap-4">
      <Panel title="Management access" description="Management roles are separate from dashboard administrator access. Only a management administrator can change them.">
        <ErrorState message={grants.error || users.error} onRetry={() => { grants.reload(); users.reload(); }} className="m-4" />
        {grants.data && users.data ? <>
          <div className="flex flex-wrap items-end gap-3 border-b border-line p-4">
            <Field label="Administrator" className="w-56">{(p) => <Select {...p} value={selectedUser} onChange={(e) => setUserId(e.target.value)}>{users.data?.map((u) => <option key={u.id} value={u.id}>{u.username}</option>)}</Select>}</Field>
            <Field label="Management role" className="w-56">{(p) => <Select {...p} value={role} onChange={(e) => setRole(e.target.value)}>{roles.map(([value, label]) => <option key={value} value={value}>{label}</option>)}</Select>}</Field>
            <Button variant="primary" disabled={busy || !selectedUser} onClick={grant}>Grant role</Button>
          </div>
          <TableScroll label="Management role grants"><table className="data-table"><thead><tr><th>Administrator</th><th>Role</th><th><span className="sr-only">Actions</span></th></tr></thead><tbody>
            {grants.data.map((g) => <tr key={`${g.userId}-${g.role}`}><td>{users.data?.find((u) => u.id === g.userId)?.username ?? g.userId}</td><td>{roles.find(([value]) => value === g.role)?.[1] ?? g.role}</td><td className="text-right">
              <ConfirmDialog trigger={<Button size="sm" variant="danger-outline">Revoke</Button>} title="Revoke management role?" description="The change takes effect immediately and is recorded in the audit log." confirmLabel="Revoke role" tone="danger" onConfirm={async () => { await api.post('management/roles/revoke', g); grants.reload(); toast.success('Management role revoked'); }} />
            </td></tr>)}
          </tbody></table></TableScroll>
        </> : !grants.error && !users.error && <Loading />}
      </Panel>
      <ManagementStatusPanel />
      <SigningKeys />
      <TaskHistory />
    </div>
  );
}

function ManagementStatusPanel() {
  const status = useApi<ManagementStatus>('management/status', 15);
  const s = status.data;
  return (
    <Panel title="Remote management" description="Signed tasks for enrolled computers. Power, session and software actions are only available after they pass Windows verification and are enabled on this server.">
      <ErrorState message={status.error} onRetry={status.reload} className="m-4" />
      {!s ? !status.error && <Loading /> : (
        <div className="grid gap-4 p-4">
          <Facts items={[
            ['Status', <Badge key="s" tone={s.status === 'RollbackDetected' ? 'danger' : s.executionEnabled ? 'success' : 'warning'}>{s.status === 'RollbackDetected' ? 'Stopped: database rollback detected' : s.executionEnabled ? 'Active: computers can receive tasks' : s.status === 'Active' ? 'Active but blocked' : 'Not active'}</Badge>],
            ['Server dispatch setting', s.dispatchConfigured ? 'Enabled' : 'Disabled'],
            ['Recovery anchor', s.anchorStatus === 'Available' ? 'Connected; integration pending' : s.anchorStatus === 'Mismatch' ? 'State does not match the database' : s.anchorStatus === 'Unavailable' ? 'Unavailable' : s.anchorStatus === 'InvalidResponse' ? 'Invalid response' : 'Not configured'],
            ['Signing key', s.activeKeyId ? `${shortKey(s.activeKeyId)}${s.activeKeyUsable ? '' : ' (private key unavailable)'}` : 'None active'],
            ['Activated', s.activatedAt ? dateTime(s.activatedAt) : null],
            ['Generation', s.generation ? <code key="g" className="text-xs">{s.generation}</code> : null],
            ['Epoch', s.epoch ? String(s.epoch) : null],
            ['Trust list version', s.trustSequence ? String(s.trustSequence) : null],
            ['Enabled actions', s.enabledTaskTypes.map((t) => taskTypeLabel[t] ?? t).join(', ')],
            ['Awaiting Windows verification', s.awaitingWindowsVerification?.length ? s.awaitingWindowsVerification.map((t) => taskTypeLabel[t] ?? t).join(', ') : null],
          ]} />
          {s.status === 'RollbackDetected' && (
            <Alert tone="danger" title="A computer has seen newer management state than this server">
              A previous recovery check flagged a possible database restore{s.rollbackDetectedAt ? ` (detected ${dateTime(s.rollbackDetectedAt)})` : ''}. No tasks are sent. Follow the documented recovery procedure before attempting to reactivate management.
            </Alert>
          )}
          {s.blockers?.length > 0 && <Alert tone="warning" title="Before tasks can be sent"><ul className="list-disc pl-5">{s.blockers.map((b) => <li key={b}>{b}</li>)}</ul></Alert>}
          <div className="flex flex-wrap gap-2">
            {s.status !== 'Active' && (
              <ConfirmDialog trigger={<Button variant="primary" disabled={!s.dispatchConfigured || !s.activeKeyUsable}>{s.generation ? 'Complete recovery and activate' : 'Activate management'}</Button>} title="Activate remote management?"
                description="A new management generation starts. Tasks created before it can never be sent. Only computers whose agents enable management and trust the active signing key will run inventory refresh tasks."
                confirmLabel="Activate" onConfirm={async () => { await api.post('management/activate'); status.reload(); toast.success('Remote management activated'); }} />
            )}
            <ConfirmDialog trigger={<Button>Start recovery</Button>} title="Start management recovery?"
              description="Use this after restoring the server database or an agent journal. Queued tasks are canceled, tasks that may have started are marked for review, and nothing is sent until management is activated again."
              confirmLabel="Start recovery" onConfirm={async () => { await api.post('management/recovery/begin'); status.reload(); toast.success('Recovery started; management is paused'); }} />
          </div>
        </div>
      )}
    </Panel>
  );
}

function SigningKeys() {
  const keys = useApi<SigningKey[]>('management/keys', 30);
  const copy = async (key: SigningKey) => {
    try { await navigator.clipboard.writeText(key.publicKey); toast.success('Public key copied'); } catch { toast.error('Copy failed; select the key text instead.'); }
  };
  return (
    <Panel title="Task signing keys" description="Keys are created on the server with the --create-management-signing-key command. Install a key's public key in each agent's Management:TrustedSigningKeys setting before activating it. Private keys never leave the server's key storage.">
      <ErrorState message={keys.error} onRetry={keys.reload} className="m-4" />
      {!keys.data ? !keys.error && <Loading /> : keys.data.length === 0 ? <EmptyState title="No signing keys">Create one on the server with the local command.</EmptyState> : (
        <TableScroll label="Task signing keys"><table className="data-table"><thead><tr><th>Key</th><th>State</th><th>Created</th><th>Public key</th><th><span className="sr-only">Actions</span></th></tr></thead><tbody>
          {keys.data.map((k) => (
            <tr key={k.keyId}>
              <td><code className="text-xs" title={k.keyId}>{shortKey(k.keyId)}</code></td>
              <td><Badge tone={keyStateTone[k.state]}>{k.state}</Badge></td>
              <td>{dateTime(k.createdAt)}<span className="block text-xs text-muted">{k.createdBy}</span></td>
              <td><Button size="sm" onClick={() => copy(k)} aria-label={`Copy public key ${shortKey(k.keyId)}`}><Copy aria-hidden="true" />Copy</Button></td>
              <td className="text-right"><div className="flex justify-end gap-2">
                {(k.state === 'Pending' || k.state === 'Retired') && <ConfirmDialog trigger={<Button size="sm">Activate</Button>} title="Use this key for new tasks?" description="Agents that do not yet trust this public key will refuse new tasks. The current key is retired." confirmLabel="Activate key" onConfirm={async () => { await api.post(`management/keys/${k.keyId}/activate`); keys.reload(); toast.success('Signing key activated'); }} />}
                {k.state !== 'Revoked' && <ConfirmDialog trigger={<Button size="sm" variant="danger-outline">Revoke</Button>} title="Revoke this signing key?" description="The key can never be used again. Revoking the active key stops all task delivery until another key is activated. Also remove it from agent configuration and delete its private key file." confirmLabel="Revoke key" tone="danger" onConfirm={async () => { await api.post(`management/keys/${k.keyId}/revoke`); keys.reload(); toast.success('Signing key revoked'); }} />}
              </div></td>
            </tr>
          ))}
        </tbody></table></TableScroll>
      )}
    </Panel>
  );
}

export function TaskTable({ tasks, reload, showComputer = true }: { tasks: ManagementTask[]; reload: () => void; showComputer?: boolean }) {
  return (
    <TableScroll label="Management tasks"><table className="data-table"><thead><tr><th>Created</th>{showComputer && <th>Computer</th>}<th>Task</th><th>Status</th><th>Result</th><th><span className="sr-only">Actions</span></th></tr></thead><tbody>
      {tasks.map((t) => {
        const [label, tone] = taskStateLabel[t.state] ?? [t.state, 'neutral'];
        return (
          <tr key={t.id}>
            <td>{dateTime(t.createdAt)}<span className="block text-xs text-muted">by {t.createdBy || 'unknown'}</span></td>
            {showComputer && <td>{t.hostname ?? t.deviceId}</td>}
            <td>{taskTypeLabel[t.type] ?? t.type}</td>
            <td><Badge tone={tone}>{label}</Badge>{(t.state === 'Running' || t.state === 'Leased') && t.progressPercent !== null && <span className="mt-1 block text-xs text-muted">{t.progressPercent}% · {t.progressMessage}</span>}</td>
            <td>{t.outcome ? <><span>{t.outcome} · {t.resultCode}</span>{t.resultDetail && <span className="block text-xs text-muted">{t.resultDetail}</span>}{t.completedAt && <span className="block text-xs text-muted">{dateTime(t.completedAt)}</span>}</> : <span className="text-muted">—</span>}</td>
            <td className="text-right">
              {t.state === 'Queued' && <ConfirmDialog trigger={<Button size="sm">Cancel</Button>} title="Cancel this task?" description="The computer has not received it yet." confirmLabel="Cancel task" onConfirm={async () => { await api.post(`management/tasks/${t.id}/cancel`); reload(); toast.success('Task canceled'); }} />}
              {t.state === 'NeedsReview' && <ConfirmDialog trigger={<Button size="sm">Close review</Button>} title="Close this task as not completed?" description="The outcome is unknown, for example because the computer stopped responding or recovery started. Check the computer before running the task again." confirmLabel="Close review" onConfirm={async () => { await api.post(`management/tasks/${t.id}/close-review`); reload(); toast.success('Review closed'); }} />}
            </td>
          </tr>
        );
      })}
    </tbody></table></TableScroll>
  );
}

function TaskHistory() {
  const tasks = useApi<ManagementTask[]>('management/tasks?limit=50', 10);
  return (
    <Panel title="Task history" description="The 50 most recent management tasks. Every change is also recorded in the audit log.">
      <ErrorState message={tasks.error} onRetry={tasks.reload} className="m-4" />
      {!tasks.data ? !tasks.error && <Loading /> : tasks.data.length === 0 ? <EmptyState title="No tasks yet">Send an inventory refresh from a computer's page.</EmptyState> : <TaskTable tasks={tasks.data} reload={tasks.reload} />}
    </Panel>
  );
}
