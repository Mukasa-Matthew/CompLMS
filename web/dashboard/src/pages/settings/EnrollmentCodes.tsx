import { Copy, Plus } from 'lucide-react';
import { useState, type FormEvent } from 'react';
import { api, type EnrollmentCode } from '../../api';
import { ago, date } from '../../format';
import { useApi } from '../../hooks';
import { cn } from '../../lib/cn';
import { Badge } from '../../ui/Badge';
import { Button } from '../../ui/Button';
import { ConfirmDialog, Dialog } from '../../ui/Dialog';
import { Field, Input, Select } from '../../ui/Field';
import { Panel, TableScroll } from '../../ui/Panel';
import { Alert, EmptyState, ErrorState, Loading } from '../../ui/States';
import { toast } from '../../ui/Toaster';
import { codeStatus, expiresIn } from './labels';

const steps = [
  ['Create a code for the lab', 'One code per lab. It can be limited to a number of computers.'],
  ['Enter it when installing the agent', 'Type the code once on each computer during setup.'],
  ['The computer joins that lab', 'It appears under Computers and starts reporting.'],
] as const;

export function EnrollmentCodes() {
  const codes = useApi<EnrollmentCode[]>('enrollment-codes');
  const [creating, setCreating] = useState(false);
  const active = codes.data?.filter((c) => c.active) ?? [];
  const old = codes.data?.filter((c) => !c.active) ?? [];

  const revoke = async (c: EnrollmentCode) => {
    await api.post(`enrollment-codes/${c.id}/revoke`);
    toast.success(`Code for ${c.label} revoked`);
    codes.reload();
  };

  return (
    <div className="grid gap-5">
      <Panel
        title="Enrollment codes"
        description="Lab computers join LabMonitor with a code. Each code places its computers in one lab."
        actions={
          <Button variant="primary" onClick={() => setCreating(true)}>
            <Plus aria-hidden="true" />
            Create code
          </Button>
        }
      >
        <ol aria-label="How a computer joins a lab" className="grid gap-px border-b border-line bg-line sm:grid-cols-3">
          {steps.map(([title, detail], i) => (
            <li key={title} className="flex gap-3 bg-subtle px-4 py-3.5 sm:px-5">
              <span aria-hidden="true" className="mt-0.5 grid size-6 shrink-0 place-items-center rounded-full bg-surface text-xs font-semibold text-primary ring-1 ring-line">
                {i + 1}
              </span>
              <div className="min-w-0">
                <p className="text-sm font-medium text-ink">{title}</p>
                <p className="mt-0.5 text-xs leading-relaxed text-muted">{detail}</p>
              </div>
            </li>
          ))}
        </ol>

        <ErrorState message={codes.error} onRetry={codes.reload} className="m-4" />
        {!codes.data ? (
          !codes.error && <Loading />
        ) : active.length === 0 ? (
          <EmptyState title="No active codes" action={<Button variant="primary" onClick={() => setCreating(true)}>Create code</Button>}>
            Create a code for a lab before installing the agent on its computers.
          </EmptyState>
        ) : (
          <TableScroll label="Active enrollment codes">
            <table className="data-table">
              <thead>
                <tr>
                  <th scope="col">Lab</th>
                  <th scope="col">Code</th>
                  <th scope="col">Computers</th>
                  <th scope="col">Expires</th>
                  <th scope="col">Last used</th>
                  <th scope="col"><span className="sr-only">Actions</span></th>
                </tr>
              </thead>
              <tbody>
                {active.map((c) => (
                  <tr key={c.id}>
                    <td className="min-w-44">
                      <span className="font-medium text-ink">{c.label}</span>
                      <span className="block text-xs text-muted">Created {date(c.createdAt)} by {c.createdBy}</span>
                    </td>
                    <td>
                      <span className="inline-block rounded border border-line bg-subtle px-1.5 py-0.5 font-mono text-xs whitespace-nowrap text-ink" title="Only the last characters are shown">
                        <span className="sr-only">Ends in </span>…{c.hint}
                      </span>
                    </td>
                    <td><Uses code={c} /></td>
                    <td><Expiry code={c} /></td>
                    <td className="whitespace-nowrap text-muted">{c.lastUsedAt ? ago(c.lastUsedAt) : 'Not yet'}</td>
                    <td className="text-right">
                      <ConfirmDialog
                        trigger={<Button size="sm" variant="danger-outline">Revoke</Button>}
                        title={`Revoke the code for ${c.label}?`}
                        description="New computers can no longer enrol with it. Computers already enrolled keep working."
                        confirmLabel="Revoke code"
                        tone="danger"
                        onConfirm={() => revoke(c)}
                      />
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </TableScroll>
        )}

        {old.length > 0 && (
          <details className="group border-t border-line">
            <summary className="cursor-pointer list-none px-4 py-3 text-sm font-medium text-primary hover:underline focus-visible:outline-2 focus-visible:outline-primary sm:px-5 [&::-webkit-details-marker]:hidden">
              <span className="group-open:hidden">Show {old.length} expired or revoked {old.length === 1 ? 'code' : 'codes'}</span>
              <span className="hidden group-open:inline">Hide expired and revoked codes</span>
            </summary>
            <TableScroll label="Expired and revoked enrollment codes">
              <table className="data-table">
                <thead>
                  <tr>
                    <th scope="col">Lab</th>
                    <th scope="col">Code</th>
                    <th scope="col">Computers enrolled</th>
                    <th scope="col">Status</th>
                  </tr>
                </thead>
                <tbody>
                  {old.map((c) => {
                    const [label, tone] = codeStatus(c);
                    return (
                      <tr key={c.id} className="text-muted">
                        <td>
                          <span className="font-medium">{c.label}</span>
                          <span className="block text-xs">Created {date(c.createdAt)} by {c.createdBy}</span>
                        </td>
                        <td className="font-mono text-xs">…{c.hint}</td>
                        <td className="tabular-nums">{c.useCount.toLocaleString()}</td>
                        <td><Badge tone={tone}>{label}</Badge>{c.revokedAt && <span className="block text-xs">{date(c.revokedAt)}</span>}</td>
                      </tr>
                    );
                  })}
                </tbody>
              </table>
            </TableScroll>
          </details>
        )}
      </Panel>
      {creating && <CreateCodeDialog onClose={() => setCreating(false)} onCreated={codes.reload} />}
    </div>
  );
}

function Uses({ code: c }: { code: EnrollmentCode }) {
  const enrolled = `${c.useCount.toLocaleString()} enrolled`;
  if (c.maxUses === null) return <span className="whitespace-nowrap"><span className="text-ink tabular-nums">{enrolled}</span><span className="block text-xs text-muted">No limit</span></span>;
  const share = Math.min(100, (c.useCount / c.maxUses) * 100);
  return (
    <div className="min-w-32">
      <span className="text-ink tabular-nums">{c.useCount.toLocaleString()} of {c.maxUses.toLocaleString()}</span>
      <div className="mt-1 h-1.5 overflow-hidden rounded-full bg-line" role="meter" aria-label={`Computers enrolled with the ${c.label} code`} aria-valuemin={0} aria-valuemax={c.maxUses} aria-valuenow={c.useCount}>
        <div className={cn('h-full rounded-full', share >= 90 ? 'bg-degraded' : 'bg-primary')} style={{ width: `${share}%` }} />
      </div>
    </div>
  );
}

function Expiry({ code: c }: { code: EnrollmentCode }) {
  if (!c.expiresAt) return <span className="text-muted">Never</span>;
  const left = expiresIn(c.expiresAt);
  return (
    <span className="whitespace-nowrap">
      <span className="text-ink">{date(c.expiresAt)}</span>
      {left && <span className={cn('block text-xs', left.soon ? 'font-medium text-degraded-ink' : 'text-muted')}>{left.text}</span>}
    </span>
  );
}

function CreateCodeDialog({ onClose, onCreated }: { onClose: () => void; onCreated: () => void }) {
  const [label, setLabel] = useState('');
  const [expiresInDays, setExpiresInDays] = useState(7);
  const [maxUses, setMaxUses] = useState('');
  const [code, setCode] = useState<string>();
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setError(undefined);
    try {
      const result = await api.post<{ code: string }>('enrollment-codes', { label, expiresInDays, maxUses: maxUses ? Number(maxUses) : null });
      setCode(result.code);
      onCreated();
    } catch (x) {
      setError(x instanceof Error ? x.message : String(x));
    } finally {
      setBusy(false);
    }
  };

  const copy = async () => {
    try {
      await navigator.clipboard.writeText(code ?? '');
      toast.success('Code copied');
    } catch {
      toast.error('Could not copy. Select the code and copy it by hand.');
    }
  };

  return (
    <Dialog open onOpenChange={(open) => !open && onClose()} title={code ? 'Copy the new code' : 'Create an enrollment code'} description={code ? 'This is the only time the full code is shown.' : undefined}>
      {code ? (
        <div className="grid gap-4">
          <output className="block rounded-md border border-line bg-subtle px-3 py-3 font-mono text-base break-all select-all">{code}</output>
          <Alert tone="warning">Store it somewhere safe, such as Bitwarden. Anyone with it can enrol computers into this lab until it expires or is revoked.</Alert>
          <div className="flex justify-end gap-2">
            <Button onClick={copy}>
              <Copy aria-hidden="true" />
              Copy code
            </Button>
            <Button variant="primary" onClick={onClose}>
              Done
            </Button>
          </div>
        </div>
      ) : (
        <form onSubmit={submit} className="grid gap-4">
          {error && <Alert tone="danger">{error}</Alert>}
          <Field label="Lab name" hint="Computers enrolled with this code join this lab.">
            {(p) => <Input {...p} value={label} onChange={(e) => setLabel(e.target.value)} placeholder="Main Lab 1" maxLength={100} required autoFocus />}
          </Field>
          <div className="grid gap-4 sm:grid-cols-2">
            <Field label="Valid for">
              {(p) => (
                <Select {...p} value={expiresInDays} onChange={(e) => setExpiresInDays(Number(e.target.value))}>
                  <option value={7}>7 days</option>
                  <option value={30}>30 days</option>
                  <option value={365}>1 year</option>
                </Select>
              )}
            </Field>
            <Field label="Number of computers" hint="Leave empty for no limit.">
              {(p) => <Input {...p} type="number" min={1} max={10000} value={maxUses} onChange={(e) => setMaxUses(e.target.value)} placeholder="No limit" />}
            </Field>
          </div>
          <div className="flex justify-end gap-2">
            <Button onClick={onClose}>Cancel</Button>
            <Button type="submit" variant="primary" disabled={busy}>
              {busy ? 'Creating…' : 'Create code'}
            </Button>
          </div>
        </form>
      )}
    </Dialog>
  );
}
