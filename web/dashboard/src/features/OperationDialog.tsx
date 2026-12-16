import { Power } from 'lucide-react';
import { useState } from 'react';
import { api } from '../api';
import { useApi } from '../hooks';
import { Badge } from '../ui/Badge';
import { Button } from '../ui/Button';
import { Dialog } from '../ui/Dialog';
import { Field, Input, Select } from '../ui/Field';
import { Alert } from '../ui/States';
import { TableScroll } from '../ui/Panel';
import { operations, type ManagementStatus, type Operation, type OperationResult } from './management';

/** Who an operation targets: specific computers or every computer in a lab. */
export type OperationScope = { kind: 'devices'; deviceIds: string[]; description: string } | { kind: 'lab'; lab: string; count: number };

/**
 * Remote power and session actions. Hidden when the signed-in administrator has no management role;
 * operations awaiting Windows verification are listed but cannot be started.
 */
export function OperationsMenu({ scope, label = 'Remote actions' }: { scope: OperationScope; label?: string }) {
  const status = useApi<ManagementStatus>('management/status', 0);
  const [operation, setOperation] = useState<Operation>();
  if (!status.data) return null;
  const enabled = new Set(status.data.enabledTaskTypes);
  return (
    <>
      <Select aria-label={label} value="" className="w-auto" onChange={(e) => setOperation(operations.find((o) => o.key === e.target.value))}>
        <option value="">{label}…</option>
        {operations.map((o) => (
          <option key={o.key} value={o.key} disabled={!enabled.has(o.taskType) || !status.data!.executionEnabled}>
            {o.label}{!enabled.has(o.taskType) ? ' (awaiting Windows verification)' : !status.data!.executionEnabled ? ' (management inactive)' : ''}
          </option>
        ))}
      </Select>
      {operation && <OperationDialog operation={operation} scope={scope} onClose={() => setOperation(undefined)} />}
    </>
  );
}

export function OperationDialog({ operation, scope, onClose }: { operation: Operation; scope: OperationScope; onClose: () => void }) {
  const count = scope.kind === 'lab' ? scope.count : scope.deviceIds.length;
  const target = scope.kind === 'lab' ? `all ${count} computer(s) in ${scope.lab}` : scope.description;
  const [delay, setDelay] = useState('300');
  const [message, setMessage] = useState('');
  const [whenActive, setWhenActive] = useState<'Skip' | 'Proceed'>('Skip');
  const [schedule, setSchedule] = useState('');
  const [confirm, setConfirm] = useState('');
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);
  const [result, setResult] = useState<OperationResult>();

  const submit = async () => {
    setBusy(true);
    setError(undefined);
    try {
      setResult(await api.post<OperationResult>('management/operations', {
        operation: operation.key,
        ...(scope.kind === 'lab' ? { lab: scope.lab } : { deviceIds: scope.deviceIds }),
        delaySeconds: operation.usesDelay ? Number(delay) : undefined,
        message: operation.usesDelay && message ? message : undefined,
        whenUserActive: operation.protectsUsers ? whenActive : undefined,
        notBefore: schedule ? new Date(schedule).toISOString() : undefined,
        confirmCount: Number(confirm),
      }));
    } catch (e) { setError(e instanceof Error ? e.message : String(e)); }
    finally { setBusy(false); }
  };

  return (
    <Dialog open onOpenChange={(o) => { if (!o && !busy) onClose(); }} title={`${operation.label}: ${target}`} className="w-[min(40rem,calc(100vw-2rem))]"
      description={result ? 'The operation was queued. Each computer reports its own result.' : 'Each computer receives a signed task. Nothing runs as a command line.'}>
      {result ? (
        <div className="grid gap-3">
          <TableScroll label="Results per computer">
            <table className="data-table">
              <thead><tr><th>Computer</th><th>Status</th><th>Note</th></tr></thead>
              <tbody>
                {result.targets.map((t) => (
                  <tr key={t.deviceId}><td>{t.hostname}</td><td><Badge tone={t.status === 'Queued' ? 'info' : 'neutral'}>{t.status === 'Queued' ? 'Queued' : 'Skipped'}</Badge></td><td className="text-muted">{t.reason}</td></tr>
                ))}
              </tbody>
            </table>
          </TableScroll>
          <p className="text-sm text-muted">Follow progress under Settings → Remote management → Recent tasks.</p>
          <div className="flex justify-end"><Button variant="primary" onClick={onClose}>Done</Button></div>
        </div>
      ) : (
        <form className="grid gap-4" onSubmit={(e) => { e.preventDefault(); void submit(); }}>
          {operation.usesDelay && (
            <div className="grid gap-4 sm:grid-cols-2">
              <Field label="Warning time (seconds)" hint="30 seconds to 1 hour. Signed-in users see the message.">{(p) => <Input {...p} type="number" min={30} max={3600} value={delay} onChange={(e) => setDelay(e.target.value)} />}</Field>
              <Field label="Message to users (optional)">{(p) => <Input {...p} maxLength={200} value={message} onChange={(e) => setMessage(e.target.value)} />}</Field>
            </div>
          )}
          {operation.protectsUsers && (
            <Field label="If someone is signed in">
              {(p) => (
                <Select {...p} value={whenActive} onChange={(e) => setWhenActive(e.target.value as 'Skip' | 'Proceed')}>
                  <option value="Skip">Leave that computer alone (recommended)</option>
                  <option value="Proceed">Warn them and {operation.verb} it anyway</option>
                </Select>
              )}
            </Field>
          )}
          <Field label="Run at (optional)" hint="Leave empty to run as soon as each computer checks in. Up to 7 days ahead.">
            {(p) => <Input {...p} type="datetime-local" value={schedule} onChange={(e) => setSchedule(e.target.value)} />}
          </Field>
          <Field label={`Type ${count} to confirm the number of computers`}>{(p) => <Input {...p} inputMode="numeric" value={confirm} onChange={(e) => setConfirm(e.target.value)} />}</Field>
          {whenActive === 'Proceed' && operation.protectsUsers && <Alert tone="warning">People signed in may lose unsaved work.</Alert>}
          {error && <Alert tone="danger">{error}</Alert>}
          <div className="flex justify-end gap-2">
            <Button onClick={onClose} disabled={busy}>Cancel</Button>
            <Button type="submit" variant={operation.protectsUsers ? 'danger' : 'primary'} disabled={busy || Number(confirm) !== count}><Power aria-hidden="true" />{operation.label}</Button>
          </div>
        </form>
      )}
    </Dialog>
  );
}

/** Lab-wide actions; the computer count comes from the server so the confirmation matches what will run. */
export function LabOperationsMenu({ lab }: { lab: string }) {
  const labs = useApi<{ lab: string; computers: number }[]>('management/labs', 0);
  const count = labs.data?.find((l) => l.lab === lab)?.computers;
  if (count === undefined) return null;
  return <OperationsMenu scope={{ kind: 'lab', lab, count }} label="Lab actions" />;
}
