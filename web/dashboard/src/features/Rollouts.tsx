import { Layers } from 'lucide-react';
import { useState, type ReactNode } from 'react';
import { api, type DevicePage } from '../api';
import { dateTime } from '../format';
import { useApi } from '../hooks';
import { link } from '../router';
import { Badge, type Tone } from '../ui/Badge';
import { Button } from '../ui/Button';
import { ConfirmDialog, Dialog } from '../ui/Dialog';
import { Field, Input, Select } from '../ui/Field';
import { Panel, PanelBody, TableScroll } from '../ui/Panel';
import { Alert, EmptyState, Loading } from '../ui/States';
import { toast } from '../ui/Toaster';
import type { DeploymentAction } from './Deployments';

export type RolloutState = 'Canary' | 'AwaitingApproval' | 'Running' | 'Paused' | 'Completed' | 'Canceled';
export type RolloutSummary = {
  id: string; packageVersionId: string; action: DeploymentAction; createdAt: string; createdBy: string; lab: string | null; targetCount: number;
  canarySize: number; maxConcurrent: number; maxFailures: number; state: RolloutState; stateReason: string | null; completedAt: string | null;
  version: string | null; counts: { state: string; count: number }[];
};
export type RolloutTarget = { deviceId: string; hostname: string | null; order: number; isCanary: boolean; state: string; detail: string | null; progress: string | null };

export const rolloutStateLabel: Record<RolloutState, [string, Tone]> = {
  Canary: ['First group running', 'info'],
  AwaitingApproval: ['Waiting for you to continue', 'warning'],
  Running: ['Running', 'info'],
  Paused: ['Paused', 'warning'],
  Completed: ['Completed', 'success'],
  Canceled: ['Canceled', 'neutral'],
};

const targetStateLabel: Record<string, [string, Tone]> = {
  Pending: ['Waiting its turn', 'neutral'],
  Queued: ['Sent', 'info'],
  Succeeded: ['Succeeded', 'success'],
  Failed: ['Failed', 'danger'],
  Skipped: ['Skipped (not ready)', 'warning'],
  Canceled: ['Canceled', 'neutral'],
};

const errorText = (e: unknown) => (e instanceof Error ? e.message : String(e));
const forbidden = (error: string | undefined) => !!error && /\((401|403)\)/.test(error);

/** Several computers or a whole lab: a small first group, your go-ahead, then limited waves. */
export function RolloutDialog({ versionId, title, action = 'Install', onClose, onCreated }: { versionId: string; title: string; action?: DeploymentAction; onClose: () => void; onCreated: () => void }) {
  const remove = action === 'Uninstall';
  const labs = useApi<{ lab: string; computers: number }[]>('management/labs');
  const [mode, setMode] = useState<'lab' | 'devices'>('lab');
  const [lab, setLab] = useState('');
  const [search, setSearch] = useState('');
  const [chosen, setChosen] = useState<Map<string, string>>(new Map());
  const devices = useApi<DevicePage>(mode === 'devices' ? `devices?${new URLSearchParams({ search, sort: 'hostname', dir: 'asc', limit: '10', offset: '0' })}` : null);
  const [canary, setCanary] = useState('2');
  const [concurrent, setConcurrent] = useState('5');
  const [failures, setFailures] = useState('2');
  const [confirm, setConfirm] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string>();

  const count = mode === 'lab' ? labs.data?.find((l) => l.lab === lab)?.computers ?? 0 : chosen.size;
  const toggle = (id: string, hostname: string) => setChosen((current) => {
    const next = new Map(current);
    if (next.has(id)) next.delete(id); else next.set(id, hostname);
    return next;
  });

  const submit = async () => {
    setBusy(true);
    setError(undefined);
    try {
      await api.post('rollouts', {
        versionId, action, ...(mode === 'lab' ? { lab } : { deviceIds: [...chosen.keys()] }),
        canarySize: Number(canary), maxConcurrent: Number(concurrent), maxFailures: Number(failures), confirmCount: Number(confirm),
      });
      toast.success(`Rollout started: the first ${canary} computer(s) go first`);
      onCreated();
      onClose();
    } catch (e) { setError(errorText(e)); }
    finally { setBusy(false); }
  };

  return (
    <Dialog open onOpenChange={(o) => { if (!o && !busy) onClose(); }} title={title} className="w-[min(44rem,calc(100vw-2rem))]"
      description={`A small first group ${remove ? 'removes it' : 'installs'} first. When it succeeds, you decide whether to continue to the rest. Every computer is checked again when its turn comes.`}>
      <form className="grid gap-4" onSubmit={(e) => { e.preventDefault(); void submit(); }}>
        <fieldset className="grid gap-2">
          <legend className="mb-1 text-sm font-medium text-ink">Computers</legend>
          <label className="flex items-center gap-2 text-sm"><input type="radio" name="scope" checked={mode === 'lab'} onChange={() => setMode('lab')} />A whole lab</label>
          <label className="flex items-center gap-2 text-sm"><input type="radio" name="scope" checked={mode === 'devices'} onChange={() => setMode('devices')} />Chosen computers</label>
        </fieldset>
        {mode === 'lab' ? (
          <Field label="Lab">
            {(p) => (
              <Select {...p} value={lab} onChange={(e) => setLab(e.target.value)}>
                <option value="">Choose a lab</option>
                {(labs.data ?? []).map((l) => <option key={l.lab} value={l.lab}>{l.lab} ({l.computers})</option>)}
              </Select>
            )}
          </Field>
        ) : (
          <div className="grid gap-2">
            <Field label="Find computers">{(p) => <Input {...p} type="search" placeholder="Hostname" value={search} onChange={(e) => setSearch(e.target.value)} />}</Field>
            {!devices.data ? <Loading rows={2} /> : (
              <ul aria-label="Computers to include" className="grid max-h-48 gap-1 overflow-y-auto">
                {devices.data.rows.map((d) => (
                  <li key={d.id}>
                    <label className="flex items-center gap-2 rounded-md px-2 py-1 text-sm hover:bg-subtle">
                      <input type="checkbox" checked={chosen.has(d.id)} onChange={() => toggle(d.id, d.hostname)} />
                      <span className="font-medium text-ink">{d.hostname}</span><span className="text-muted">{[d.location, d.status].filter(Boolean).join(' · ')}</span>
                    </label>
                  </li>
                ))}
              </ul>
            )}
            {chosen.size > 0 && <p className="text-sm text-muted">Chosen: {[...chosen.values()].join(', ')}</p>}
          </div>
        )}
        <div className="grid gap-4 sm:grid-cols-3">
          <Field label="First group" hint="Computers that go first (1–20).">{(p) => <Input {...p} type="number" min={1} max={20} value={canary} onChange={(e) => setCanary(e.target.value)} />}</Field>
          <Field label="At the same time" hint="Most computers working at once (1–50).">{(p) => <Input {...p} type="number" min={1} max={50} value={concurrent} onChange={(e) => setConcurrent(e.target.value)} />}</Field>
          <Field label="Pause after failures" hint="Stops sending to more computers.">{(p) => <Input {...p} type="number" min={1} value={failures} onChange={(e) => setFailures(e.target.value)} />}</Field>
        </div>
        <Field label={`Type ${count} to confirm the number of computers`}>{(p) => <Input {...p} inputMode="numeric" value={confirm} onChange={(e) => setConfirm(e.target.value)} />}</Field>
        {error && <Alert tone="danger">{error}</Alert>}
        <div className="flex justify-end gap-2">
          <Button onClick={onClose} disabled={busy}>Cancel</Button>
          <Button type="submit" variant="primary" disabled={busy || count === 0 || Number(confirm) !== count}><Layers aria-hidden="true" />Start rollout</Button>
        </div>
      </form>
    </Dialog>
  );
}

function progressText(r: RolloutSummary) {
  const by = Object.fromEntries(r.counts.map((c) => [c.state, c.count]));
  return [
    ['Succeeded', 'succeeded'], ['Failed', 'failed'], ['Skipped', 'skipped'], ['Queued', 'sent'], ['Pending', 'waiting'], ['Canceled', 'canceled'],
  ].filter(([k]) => by[k!]).map(([k, word]) => `${by[k!]} ${word}`).join(' · ');
}

export function RolloutsPanel({ versionId, refreshKey }: { versionId: string; refreshKey?: number }) {
  const { data, error, reload } = useApi<RolloutSummary[]>(`rollouts?versionId=${versionId}${refreshKey ? `&r=${refreshKey}` : ''}`, 10);
  const [open, setOpen] = useState<string>();
  if (forbidden(error)) return null;
  if (data !== undefined && !Array.isArray(data)) return null;
  const act = async (id: string, verb: 'continue' | 'pause' | 'cancel', message: string) => {
    await api.post(`rollouts/${id}/${verb}`);
    toast.success(message);
    reload();
  };
  return (
    <Panel title="Rollouts" description="Installations and removals on several computers, in stages.">
      {error ? <PanelBody><Alert tone="danger">{error}</Alert></PanelBody> : !data ? <Loading rows={2} /> : data.length === 0 ? <EmptyState title="No rollouts yet" /> : (
        <TableScroll label="Rollouts">
          <table className="data-table">
            <thead><tr><th>Started</th><th>Action</th><th>Computers</th><th>Status</th><th>Progress</th><th><span className="sr-only">Actions</span></th></tr></thead>
            <tbody>
              {data.map((r) => {
                const [label, tone] = rolloutStateLabel[r.state] ?? [r.state, 'neutral'];
                return (
                  <RolloutRow key={r.id} rollout={r} expanded={open === r.id}>
                    <td className="whitespace-nowrap">{dateTime(r.createdAt)}<span className="block text-xs text-muted">{r.createdBy}</span></td>
                    <td>{r.action === 'Uninstall' ? 'Remove' : 'Install'}</td>
                    <td>{r.lab ?? `${r.targetCount} chosen`}<span className="block text-xs text-muted">first {r.canarySize}, {r.maxConcurrent} at a time</span></td>
                    <td><Badge tone={tone}>{label}</Badge>{r.stateReason && <span className="mt-1 block max-w-xs text-xs text-muted">{r.stateReason}</span>}</td>
                    <td className="text-sm">{progressText(r)}</td>
                    <td>
                      <div className="flex flex-wrap justify-end gap-1">
                        {(r.state === 'AwaitingApproval' || r.state === 'Paused') && (
                          <ConfirmDialog trigger={<Button size="sm" variant="primary">Continue</Button>} title="Continue this rollout?"
                            description={r.state === 'Paused' ? 'Failures so far count as reviewed. The failure limit applies to new failures from now on.' : 'The remaining computers receive the task in waves.'}
                            confirmLabel="Continue" onConfirm={() => act(r.id, 'continue', 'Rollout continued')} />
                        )}
                        {(r.state === 'Canary' || r.state === 'Running' || r.state === 'AwaitingApproval') && <Button size="sm" onClick={() => void act(r.id, 'pause', 'Rollout paused')}>Pause</Button>}
                        {r.state !== 'Completed' && r.state !== 'Canceled' && (
                          <ConfirmDialog trigger={<Button size="sm" variant="danger-outline">Cancel</Button>} title="Cancel this rollout?"
                            description="Computers that have not started are withdrawn. A computer already working finishes, and its result is recorded." confirmLabel="Cancel rollout" tone="danger"
                            onConfirm={() => act(r.id, 'cancel', 'Rollout canceled')} />
                        )}
                        <Button size="sm" variant="ghost" aria-expanded={open === r.id} onClick={() => setOpen(open === r.id ? undefined : r.id)}>{open === r.id ? 'Hide' : 'Details'}</Button>
                      </div>
                    </td>
                  </RolloutRow>
                );
              })}
            </tbody>
          </table>
        </TableScroll>
      )}
    </Panel>
  );
}

function RolloutRow({ rollout, expanded, children }: { rollout: RolloutSummary; expanded: boolean; children: ReactNode }) {
  return (
    <>
      <tr>{children}</tr>
      {expanded && <tr><td colSpan={6} className="bg-subtle"><RolloutTargets id={rollout.id} /></td></tr>}
    </>
  );
}

function RolloutTargets({ id }: { id: string }) {
  const { data, error } = useApi<{ targets: RolloutTarget[] }>(`rollouts/${id}`, 10);
  if (error) return <Alert tone="danger">{error}</Alert>;
  if (!data) return <Loading rows={2} />;
  return (
    <ul aria-label="Computers in this rollout" className="grid gap-1 py-1">
      {data.targets.map((t) => {
        const [label, tone] = targetStateLabel[t.state] ?? [t.state, 'neutral'];
        return (
          <li key={t.deviceId} className="flex flex-wrap items-baseline gap-2 text-sm">
            <a className="font-medium text-primary hover:underline" href={link('devices', t.deviceId)}>{t.hostname ?? t.deviceId}</a>
            {t.isCanary && <Badge tone="info">First group</Badge>}
            <Badge tone={tone}>{label}</Badge>
            <span className="text-muted">{t.detail ?? t.progress ?? ''}</span>
          </li>
        );
      })}
    </ul>
  );
}
