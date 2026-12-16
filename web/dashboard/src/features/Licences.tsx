import { useState, type FormEvent } from 'react';
import { api } from '../api';
import { useApi } from '../hooks';
import { cn } from '../lib/cn';
import { link } from '../router';
import { Badge } from '../ui/Badge';
import { Button } from '../ui/Button';
import { Dialog } from '../ui/Dialog';
import { Field, Input } from '../ui/Field';
import { Panel, PanelBody } from '../ui/Panel';
import { Alert, Loading } from '../ui/States';
import { toast } from '../ui/Toaster';

export type LicenceUse = {
  seats: number | null;
  used: number;
  computers: { deviceId: string; hostname: string | null; application: string | null; pending: boolean }[];
};

const MaxSeats = 100_000;
const errorText = (e: unknown) => (e instanceof Error ? e.message : String(e));
const forbidden = (error: string | undefined) => !!error && /\((401|403)\)/.test(error);

/** Parses the licence field: empty means "do not count"; otherwise a whole number in range, or an error message. */
export function parseSeats(text: string): { seats: number | null } | { error: string } {
  const trimmed = text.trim();
  if (trimmed === '') return { seats: null };
  if (!/^\d+$/.test(trimmed)) return { error: 'Enter a whole number, or leave it empty.' };
  const seats = Number(trimmed);
  if (seats < 1 || seats > MaxSeats) return { error: `Enter a number from 1 to ${MaxSeats.toLocaleString()}, or leave it empty.` };
  return { seats };
}

/** Optional licence counting for one package. Free applications leave it empty and nothing is counted. */
export function LicencesPanel({ packageId, archived, refreshKey }: { packageId: string; archived: boolean; refreshKey?: number }) {
  const { data, error, reload } = useApi<LicenceUse>(`catalog/packages/${packageId}/licences${refreshKey ? `?r=${refreshKey}` : ''}`, 30);
  const [editing, setEditing] = useState(false);
  if (forbidden(error)) return null;
  if (data !== undefined && (data === null || typeof data !== 'object' || !('used' in data))) return null;
  const full = data?.seats != null && data.used >= data.seats;
  return (
    <Panel
      title="Licences"
      description="Optional. Record how many licences you own and LabMonitor stops installs that would use more."
      actions={!archived && data && <Button size="sm" onClick={() => setEditing(true)}>{data.seats == null ? 'Count licences' : 'Change'}</Button>}
    >
      <PanelBody>
        {error ? <Alert tone="danger">{error}</Alert> : !data ? <Loading rows={2} /> : data.seats == null ? (
          <p className="text-sm text-muted">Not counted. Leave it this way for free applications.</p>
        ) : (
          <div className="grid gap-3">
            <div>
              <p className="text-sm text-ink"><span className="text-lg font-semibold tabular-nums">{data.used}</span> of <span className="tabular-nums">{data.seats}</span> licences in use</p>
              <div className="mt-1.5 h-2 overflow-hidden rounded-full bg-line" role="meter" aria-label="Licences in use" aria-valuemin={0} aria-valuemax={data.seats} aria-valuenow={data.used}>
                <div className={cn('h-full rounded-full', full ? 'bg-offline' : data.used / data.seats >= 0.8 ? 'bg-degraded' : 'bg-primary')}
                  style={{ width: `${Math.min(100, (data.used / data.seats) * 100)}%` }} />
              </div>
              {full && <p className="mt-2 text-sm text-ink">All licences are in use. Installing on another computer is blocked until one is freed or you record more.</p>}
            </div>
            {data.computers.length > 0 && (
              <ul aria-label="Computers using a licence" className="grid gap-1">
                {data.computers.map((c) => (
                  <li key={c.deviceId} className="flex flex-wrap items-baseline gap-2 text-sm">
                    <a className="font-medium text-primary hover:underline" href={link('devices', c.deviceId)}>{c.hostname ?? c.deviceId}</a>
                    {c.pending ? <Badge tone="info">Installing</Badge> : <span className="text-muted">{c.application}</span>}
                  </li>
                ))}
              </ul>
            )}
            <p className="text-xs text-muted">Counted from each computer's latest software list, plus installs already sent. Removing the application frees its licence once the computer next reports its software.</p>
          </div>
        )}
      </PanelBody>
      {editing && data && <LicenceDialog packageId={packageId} current={data} onClose={() => setEditing(false)} onSaved={() => { setEditing(false); reload(); }} />}
    </Panel>
  );
}

function LicenceDialog({ packageId, current, onClose, onSaved }: { packageId: string; current: LicenceUse; onClose: () => void; onSaved: () => void }) {
  const [text, setText] = useState(current.seats?.toString() ?? '');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string>();
  const parsed = parseSeats(text);
  const below = 'seats' in parsed && parsed.seats !== null && parsed.seats < current.used;
  const save = async (event: FormEvent) => {
    event.preventDefault();
    if ('error' in parsed) return setError(parsed.error);
    setBusy(true);
    setError(undefined);
    try {
      await api.put(`catalog/packages/${packageId}/licences`, { seats: parsed.seats });
      toast.success(parsed.seats === null ? 'Licences are no longer counted' : 'Licences saved');
      onSaved();
    } catch (e) {
      setError(errorText(e));
    } finally {
      setBusy(false);
    }
  };
  return (
    <Dialog open onOpenChange={(open) => !open && onClose()} title="Licences owned" description="Leave empty to stop counting. Nothing is installed or removed by changing this.">
      <form onSubmit={save} className="grid gap-4">
        <Field label="Number of licences" hint="Each computer that has the application uses one.">
          {(props) => <Input {...props} inputMode="numeric" value={text} onChange={(e) => setText(e.target.value)} placeholder="Not counted" autoFocus />}
        </Field>
        {'error' in parsed && text.trim() !== '' && <p className="text-sm text-offline">{parsed.error}</p>}
        {below && <Alert tone="warning">{current.used} computers already have it. No more installs are allowed until enough are removed. Nothing is removed automatically.</Alert>}
        {error && <Alert tone="danger">{error}</Alert>}
        <div className="flex justify-end gap-2">
          <Button type="button" variant="ghost" onClick={onClose}>Cancel</Button>
          <Button type="submit" variant="primary" disabled={busy || 'error' in parsed}>Save</Button>
        </div>
      </form>
    </Dialog>
  );
}
