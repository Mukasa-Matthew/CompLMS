import { CircleAlert, CircleCheck, CircleX, Send } from 'lucide-react';
import { useState } from 'react';
import { api, type DevicePage } from '../api';
import { dateTime } from '../format';
import { useApi } from '../hooks';
import { link } from '../router';
import { Badge, type Tone } from '../ui/Badge';
import { Button } from '../ui/Button';
import { Dialog } from '../ui/Dialog';
import { Field, Input } from '../ui/Field';
import { Panel, TableScroll } from '../ui/Panel';
import { Alert, EmptyState, Loading } from '../ui/States';
import { toast } from '../ui/Toaster';
import { taskStateLabel } from './management';

export type ReadinessCheck = { name: string; status: 'Pass' | 'Warn' | 'Fail'; detail: string };
export type DeploymentReadiness = { canDeploy: boolean; checks: ReadinessCheck[] };
export type DeploymentAction = 'Install' | 'Uninstall';
export type DeploymentRow = {
  id: string; deviceId: string; packageVersionId: string; taskId: string; action: DeploymentAction; rolloutId: string | null; createdAt: string; createdBy: string;
  resultCode: string | null; resultDetail: string | null; completedAt: string | null;
  hostname: string | null; version: string | null; package: string | null; state: string; progress: string | null;
};

/** What the agent reported, in words. Installation is only "done" after the computer verified it in its own registry. */
export const resultLabel: Record<string, [string, Tone]> = {
  Installed: ['Installed and verified', 'success'],
  InstalledRestartRequired: ['Installed; restart needed', 'warning'],
  AlreadyInstalled: ['Already installed', 'success'],
  PendingRestart: ['Waiting for a restart first', 'warning'],
  LowDiskSpace: ['Not enough disk space', 'danger'],
  DownloadFailed: ['Download refused or failed', 'danger'],
  ChecksumMismatch: ['Installer did not match the approved file', 'danger'],
  InstallerTimedOut: ['Installer timed out', 'danger'],
  InstallerFailed: ['Installer reported an error', 'danger'],
  VerificationFailed: ['Installer finished but the application was not found', 'danger'],
  InvalidParameters: ['Rejected by the computer', 'danger'],
  Uninstalled: ['Removed and verified', 'success'],
  UninstalledRestartRequired: ['Removed; restart needed', 'warning'],
  NotInstalled: ['Was not installed', 'neutral'],
  AmbiguousApplication: ['Several matching entries; nothing run', 'danger'],
  UninstallerNotAllowed: ['Uninstaller not in an allowed location', 'danger'],
  UninstallerFailed: ['Uninstaller reported an error', 'danger'],
  UninstallerTimedOut: ['Uninstaller timed out', 'danger'],
};

const checkIcon = { Pass: CircleCheck, Warn: CircleAlert, Fail: CircleX } as const;
const checkTone = { Pass: 'text-online-ink', Warn: 'text-degraded-ink', Fail: 'text-offline-ink' } as const;

export function ReadinessList({ readiness }: { readiness: DeploymentReadiness }) {
  return (
    <ul aria-label="Readiness checks" className="grid gap-2">
      {readiness.checks.map((c) => {
        const Icon = checkIcon[c.status] ?? CircleAlert;
        return (
          <li key={c.name} className="flex items-start gap-2 text-sm">
            <Icon aria-hidden="true" className={`mt-0.5 size-4 shrink-0 ${checkTone[c.status] ?? ''}`} />
            <span><span className="font-medium text-ink">{c.name}</span><span className="sr-only">: {c.status === 'Pass' ? 'passed' : c.status === 'Warn' ? 'warning' : 'blocked'}</span> <span className="text-muted">{c.detail}</span></span>
          </li>
        );
      })}
    </ul>
  );
}

/** Pick one computer, show every readiness check, and queue the signed installation (or removal) only when nothing blocks it. */
export function DeployDialog({ versionId, title, action = 'Install', onClose, onDeployed }: { versionId: string; title: string; action?: DeploymentAction; onClose: () => void; onDeployed: () => void }) {
  const remove = action === 'Uninstall';
  const [search, setSearch] = useState('');
  const [device, setDevice] = useState<{ id: string; hostname: string }>();
  const devices = useApi<DevicePage>(device ? null : `devices?${new URLSearchParams({ search, sort: 'hostname', dir: 'asc', limit: '8', offset: '0' })}`);
  const readiness = useApi<DeploymentReadiness>(device ? `catalog/versions/${versionId}/readiness?deviceId=${device.id}${remove ? '&action=Uninstall' : ''}` : null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string>();

  const deploy = async () => {
    if (!device) return;
    setBusy(true);
    setError(undefined);
    try {
      await api.post('deployments', { versionId, deviceId: device.id, ...(remove ? { action } : {}) });
      toast.success(`${remove ? 'Removal' : 'Installation'} queued for ${device.hostname}`);
      onDeployed();
      onClose();
    } catch (e) { setError(e instanceof Error ? e.message : String(e)); }
    finally { setBusy(false); }
  };

  return (
    <Dialog open onOpenChange={(o) => { if (!o && !busy) onClose(); }} title={title} className="w-[min(40rem,calc(100vw-2rem))]"
      description={remove
        ? "The computer receives a signed task, runs the application's own uninstaller with the approved settings, and confirms the application is gone."
        : 'The computer receives a signed task, downloads the approved installer, checks its fingerprint and confirms the installation itself.'}>
      {!device ? (
        <div className="grid gap-3">
          <Field label="Find a computer">{(p) => <Input {...p} type="search" autoFocus placeholder="Hostname" value={search} onChange={(e) => setSearch(e.target.value)} />}</Field>
          {!devices.data ? <Loading rows={3} /> : devices.data.rows.length === 0 ? <EmptyState title="No matching computers" /> : (
            <ul aria-label="Computers" className="grid gap-1">
              {devices.data.rows.map((d) => (
                <li key={d.id}>
                  <button type="button" onClick={() => setDevice({ id: d.id, hostname: d.hostname })}
                    className="flex w-full items-center justify-between rounded-md px-3 py-2 text-left text-sm hover:bg-subtle focus-visible:outline-2 focus-visible:outline-primary">
                    <span className="font-medium text-ink">{d.hostname}</span>
                    <span className="text-muted">{[d.location, d.status].filter(Boolean).join(' · ')}</span>
                  </button>
                </li>
              ))}
            </ul>
          )}
          <div className="flex justify-end"><Button onClick={onClose}>Cancel</Button></div>
        </div>
      ) : (
        <div className="grid gap-4">
          <p className="text-sm">Computer: <span className="font-medium text-ink">{device.hostname}</span> <button type="button" className="text-primary hover:underline" onClick={() => setDevice(undefined)} disabled={busy}>Change</button></p>
          {readiness.error ? <Alert tone="danger">{readiness.error}</Alert> : !readiness.data ? <Loading rows={4} /> : (
            <>
              <ReadinessList readiness={readiness.data} />
              {!readiness.data.canDeploy && <Alert tone="warning" title={remove ? 'Cannot remove yet' : 'Cannot install yet'}>Resolve the blocked checks above. Nothing has been sent.</Alert>}
            </>
          )}
          {error && <Alert tone="danger">{error}</Alert>}
          <div className="flex justify-end gap-2">
            <Button onClick={onClose} disabled={busy}>Cancel</Button>
            <Button variant="primary" onClick={() => void deploy()} disabled={busy || !readiness.data?.canDeploy}><Send aria-hidden="true" />{remove ? 'Remove from' : 'Install on'} {device.hostname}</Button>
          </div>
        </div>
      )}
    </Dialog>
  );
}

export function DeploymentHistory({ query, showComputer = true, showPackage = true, refreshKey }: { query: string; showComputer?: boolean; showPackage?: boolean; refreshKey?: number }) {
  const { data, error } = useApi<DeploymentRow[]>(`deployments?${query}${refreshKey ? `&r=${refreshKey}` : ''}`, 10);
  if (error && /\((401|403)\)/.test(error)) return null;
  // Never let an unexpected response break the page this panel sits on.
  if (data !== undefined && !Array.isArray(data)) return null;
  return (
    <Panel title="Installations" description="Each row is one signed installation or removal task and what the computer reported.">
      {error ? <Alert tone="danger">{error}</Alert> : !data ? <Loading rows={2} /> : data.length === 0 ? <EmptyState title="No installations yet" /> : (
        <TableScroll label="Installations">
          <table className="data-table">
            <thead><tr><th>Queued</th>{showComputer && <th>Computer</th>}{showPackage && <th>Application</th>}<th>Action</th><th>Status</th><th>Details</th></tr></thead>
            <tbody>
              {data.map((d) => {
                const [label, tone] = d.resultCode ? resultLabel[d.resultCode] ?? [d.resultCode, d.state === 'Succeeded' ? 'success' : 'danger'] : taskStateLabel[d.state] ?? [d.state, 'neutral'];
                return (
                  <tr key={d.id}>
                    <td className="whitespace-nowrap">{dateTime(d.createdAt)}<span className="block text-xs text-muted">{d.createdBy}</span></td>
                    {showComputer && <td>{d.hostname ? <a className="text-primary hover:underline" href={link('devices', d.deviceId)}>{d.hostname}</a> : '—'}</td>}
                    {showPackage && <td>{[d.package, d.version].filter(Boolean).join(' ')}</td>}
                    <td>{d.action === 'Uninstall' ? 'Remove' : 'Install'}{d.rolloutId && <span className="block text-xs text-muted">Rollout</span>}</td>
                    <td><Badge tone={tone}>{label}</Badge></td>
                    <td className="max-w-md break-words text-muted">{d.resultDetail ?? d.progress ?? ''}{d.completedAt && <span className="block text-xs">Finished {dateTime(d.completedAt)}</span>}</td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </TableScroll>
      )}
    </Panel>
  );
}
