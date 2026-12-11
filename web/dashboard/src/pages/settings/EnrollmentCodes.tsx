import { Copy, Plus } from 'lucide-react';
import { useState, type FormEvent } from 'react';
import { api, type EnrollmentCode } from '../../api';
import { dateTime, date } from '../../format';
import { useApi } from '../../hooks';
import { Badge } from '../../ui/Badge';
import { Button } from '../../ui/Button';
import { ConfirmDialog, Dialog } from '../../ui/Dialog';
import { Field, Input, Select } from '../../ui/Field';
import { Panel, TableScroll } from '../../ui/Panel';
import { Alert, EmptyState, ErrorState, Loading } from '../../ui/States';
import { toast } from '../../ui/Toaster';
import { codeStatus } from './labels';

export function EnrollmentCodes() {
  const codes = useApi<EnrollmentCode[]>('enrollment-codes');
  const [creating, setCreating] = useState(false);

  return (
    <Panel
      title="Enrollment codes"
      description="Create one code per lab. Computers enrolled with a code join that lab automatically."
      actions={
        <Button variant="primary" onClick={() => setCreating(true)}>
          <Plus aria-hidden="true" />
          Create code
        </Button>
      }
    >
      <ErrorState message={codes.error} onRetry={codes.reload} className="m-4" />
      {!codes.data ? (
        !codes.error && <Loading />
      ) : codes.data.length === 0 ? (
        <EmptyState title="No enrollment codes yet" action={<Button variant="primary" onClick={() => setCreating(true)}>Create code</Button>}>
          Create a code, then enter it once when installing the agent on each lab computer.
        </EmptyState>
      ) : (
        <TableScroll label="Enrollment codes">
          <table className="data-table">
            <thead>
              <tr>
                <th scope="col">Lab</th>
                <th scope="col">Code ends in</th>
                <th scope="col">Created</th>
                <th scope="col">Expires</th>
                <th scope="col" className="text-right">
                  Computers
                </th>
                <th scope="col">Status</th>
                <th scope="col">
                  <span className="sr-only">Actions</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {codes.data.map((c) => {
                const [label, tone] = codeStatus(c);
                return (
                  <tr key={c.id}>
                    <td className="font-medium">{c.label}</td>
                    <td className="font-mono text-xs">…{c.hint}</td>
                    <td>
                      {dateTime(c.createdAt)}
                      <div className="text-xs text-muted">by {c.createdBy}</div>
                    </td>
                    <td>{c.expiresAt ? date(c.expiresAt) : 'Never'}</td>
                    <td className="text-right tabular-nums">
                      {c.useCount.toLocaleString()} of {c.maxUses?.toLocaleString() ?? 'any number'}
                    </td>
                    <td>
                      <Badge tone={tone}>{label}</Badge>
                    </td>
                    <td className="text-right">
                      {c.active && (
                        <ConfirmDialog
                          trigger={
                            <Button size="sm" variant="danger-outline">
                              Revoke
                            </Button>
                          }
                          title={`Revoke the code for ${c.label}?`}
                          description="New computers can no longer enrol with it. Computers already enrolled keep working."
                          confirmLabel="Revoke code"
                          tone="danger"
                          onConfirm={async () => {
                            await api.post(`enrollment-codes/${c.id}/revoke`);
                            toast.success(`Code for ${c.label} revoked`);
                            codes.reload();
                          }}
                        />
                      )}
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </TableScroll>
      )}
      {creating && (
        <CreateCodeDialog
          onClose={() => setCreating(false)}
          onCreated={codes.reload}
        />
      )}
    </Panel>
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
