import { ArrowLeft, Check, Plus } from 'lucide-react';
import { useState } from 'react';
import { api } from '../api';
import { displayName, field, malwareLabel, signatureLabel, type ArtifactPage } from '../features/catalog';
import {
  emptyProfile, historyLabel, joinArguments, lifecycle, parseCodes, splitArguments, versionStateLabel,
  type InstallProfile, type PackageDetail, type PackageVersion,
} from '../features/packages';
import { DeployDialog, DeploymentHistory, type DeploymentAction } from '../features/Deployments';
import { LicencesPanel } from '../features/Licences';
import { RolloutDialog, RolloutsPanel } from '../features/Rollouts';
import { bytes, dateTime } from '../format';
import { useApi } from '../hooks';
import { cn } from '../lib/cn';
import { link, navigate } from '../router';
import { Badge } from '../ui/Badge';
import { Button } from '../ui/Button';
import { ConfirmDialog, Dialog } from '../ui/Dialog';
import { Facts } from '../ui/Facts';
import { Field, Input, Select, Textarea } from '../ui/Field';
import { PageHeader } from '../ui/PageHeader';
import { Panel, PanelBody, TableScroll } from '../ui/Panel';
import { Alert, EmptyState, ErrorState, Loading } from '../ui/States';
import { toast } from '../ui/Toaster';

const errorText = (e: unknown) => (e instanceof Error ? e.message : String(e));

export function PackagePage({ id }: { id: string }) {
  const { data, error, reload } = useApi<PackageDetail>(`catalog/packages/${encodeURIComponent(id)}`, 15);
  const back = <a href={link('software', 'packages')} className="mb-3 inline-flex items-center gap-1 text-sm text-primary hover:underline"><ArrowLeft aria-hidden="true" className="size-4" />Packages</a>;
  if (error && !data) return <><PageHeader before={back} title="Package" /><ErrorState message={error} onRetry={reload} /></>;
  if (!data) return <Loading rows={6} />;
  const archived = data.archivedAt !== null;
  return (
    <>
      <PageHeader
        before={back}
        title={data.name}
        description={[data.publisher, data.description].filter(Boolean).join(' · ') || undefined}
        actions={!archived && (
          <>
            <AddVersion packageId={data.id} onDone={reload} />
            <ConfirmDialog trigger={<Button variant="danger-outline">Archive package</Button>} title="Archive this package?"
              description="All its versions are archived and can no longer be tested or approved. Approved versions must be revoked first." confirmLabel="Archive package" tone="danger"
              onConfirm={async () => { await api.post(`catalog/packages/${data.id}/archive`); toast.success('Package archived'); reload(); }} />
          </>
        )}
      />
      <div className="grid gap-5">
        {archived && <Alert tone="warning" title="Archived">This package was archived on {dateTime(data.archivedAt!)}.</Alert>}
        {data.versions.length === 0 ? (
          <Panel title="Versions"><EmptyState title="No versions yet">Add a version from an installer in the catalog.</EmptyState></Panel>
        ) : data.versions.map((v) => <VersionPanel key={v.id} version={v} onChange={reload} />)}
        <LicencesPanel packageId={data.id} archived={archived} />
        <Panel title="History" description="Every change to this package is recorded in the audit log.">
          {data.history.length === 0 ? <EmptyState title="No history" /> : (
            <TableScroll label="Package history">
              <table className="data-table">
                <thead><tr><th>When</th><th>Who</th><th>What</th><th>Details</th></tr></thead>
                <tbody>
                  {data.history.map((h, i) => (
                    <tr key={i}>
                      <td className="whitespace-nowrap">{dateTime(h.at)}</td>
                      <td>{h.actor}</td>
                      <td>{historyLabel[h.action] ?? h.action}{h.target && h.target !== data.id && <span className="block text-xs text-muted">Version {data.versions.find((v) => v.id === h.target)?.version ?? ''}</span>}</td>
                      <td className="max-w-md break-words text-muted">{h.detail}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </TableScroll>
          )}
        </Panel>
      </div>
    </>
  );
}

function Stepper({ state }: { state: string }) {
  const reached = lifecycle.indexOf(state as never);
  return (
    <ol aria-label="Approval progress" className="flex flex-wrap items-center gap-x-2 gap-y-1 text-sm">
      {lifecycle.map((step, i) => {
        const done = reached >= i;
        return (
          <li key={step} aria-current={reached === i ? 'step' : undefined} className="flex items-center gap-2">
            {i > 0 && <span aria-hidden="true" className={cn('h-px w-5', done ? 'bg-primary' : 'bg-line')} />}
            <span className={cn('inline-flex items-center gap-1 rounded-full px-2 py-0.5', done ? 'bg-primary-soft text-primary-strong' : 'text-muted')}>
              {done && <Check aria-hidden="true" className="size-3.5" />}{versionStateLabel[step]?.[0] ?? step}
            </span>
          </li>
        );
      })}
    </ol>
  );
}

function VersionPanel({ version: v, onChange }: { version: PackageVersion; onChange: () => void }) {
  const [label, tone] = versionStateLabel[v.state] ?? [v.state, 'neutral'];
  const a = v.artifact;
  const closed = v.state === 'Revoked' || v.state === 'Archived';
  const [deployed, setDeployed] = useState(0);
  const act = async (path: string, body?: unknown, message?: string) => {
    await api.post(`catalog/versions/${v.id}/${path}`, body);
    if (message) toast.success(message);
    onChange();
  };
  return (
    <>
    <Panel
      title={<span className="flex flex-wrap items-center gap-2">Version {v.version}<Badge tone={tone}>{label}</Badge></span>}
      description={`Added by ${v.createdBy} on ${dateTime(v.createdAt)}`}
      actions={!closed && v.state !== 'Approved' && (
        <ConfirmDialog trigger={<Button size="sm" variant="ghost">Archive version</Button>} title={`Archive version ${v.version}?`} description="It can no longer be tested or approved." confirmLabel="Archive" onConfirm={() => act('archive', undefined, 'Version archived')} />
      )}
    >
      <PanelBody className="grid gap-5">
        {!closed && <Stepper state={v.state} />}
        {v.state === 'Revoked' && (
          <Alert tone="danger" title="Approval revoked" action={v.profile.uninstallArguments !== null && <VersionActions version={v} install={false} onDone={() => setDeployed((n) => n + 1)} />}>
            {v.revokedReason} ({v.revokedBy}, {dateTime(v.revokedAt!)}). It can no longer be installed{v.profile.uninstallArguments !== null ? ', but it can still be removed from computers' : ''}.
          </Alert>
        )}
        {v.state === 'Approved' && (v.deploymentBlocker
          ? <Alert tone="danger" title="Not deployable">{v.deploymentBlocker}</Alert>
          : <Alert tone="success" title="Approved for deployment" action={<VersionActions version={v} install onDone={() => setDeployed((n) => n + 1)} />}>Approved by {v.approvedBy} on {dateTime(v.approvedAt!)}. The installer and its settings are locked; any change withdraws the approval.</Alert>)}
        <div className="grid gap-5 lg:grid-cols-2">
          <section aria-label="Installer">
            <h3 className="mb-2 text-sm font-semibold text-ink">Installer</h3>
            {a ? (
              <Facts items={[
                ['File', <a key="f" className="text-primary hover:underline" href={link('software', 'catalog', a.id)}>{a.fileName}</a>],
                ['Size', bytes(a.size)],
                ['Architecture', a.architecture],
                ['Digital signature', <Badge key="s" tone={signatureLabel(a.signatureStatus)[1]}>{signatureLabel(a.signatureStatus)[0]}</Badge>],
                ['Malware scan', <Badge key="m" tone={malwareLabel(a.malwareStatus)[1]}>{malwareLabel(a.malwareStatus)[0]}</Badge>],
                ['SHA-256', <code key="h" className="text-xs break-all">{a.sha256}</code>],
              ]} />
            ) : <Alert tone="danger">The installer record is missing.</Alert>}
          </section>
          <section aria-label="Review and testing">
            <h3 className="mb-2 text-sm font-semibold text-ink">Review and testing</h3>
            <Facts items={[
              ['Security review', v.securityReviewedAt ? `${v.securityReviewedBy}, ${dateTime(v.securityReviewedAt)}` : 'Not reviewed'],
              ['Signature exception', v.signatureExceptionReason],
              ['Last test', v.lastTestResult && `${v.lastTestResult} (${v.testedBy}, ${dateTime(v.testedAt!)})`],
              ['Test evidence', v.testEvidence],
              ['Approval', v.approvedAt ? `${v.approvedBy}, ${dateTime(v.approvedAt)}` : 'Not approved'],
            ]} />
          </section>
        </div>
        {!closed && <NextStep version={v} act={act} />}
        <ProfileEditor key={v.executionHash ?? v.id} version={v} disabled={closed} onSaved={onChange} />
      </PanelBody>
    </Panel>
    {(v.state === 'Approved' || v.state === 'Revoked') && <RolloutsPanel versionId={v.id} refreshKey={deployed} />}
    {(v.state === 'Approved' || v.state === 'Revoked') && <DeploymentHistory query={`versionId=${v.id}`} showPackage={false} refreshKey={deployed} />}
    </>
  );
}

/** Install (approved versions) and remove (when the approved settings include a silent uninstall) on one computer or several. */
function VersionActions({ version: v, install, onDone }: { version: PackageVersion; install: boolean; onDone: () => void }) {
  const [open, setOpen] = useState<{ action: DeploymentAction; many: boolean }>();
  const removable = v.profile.uninstallArguments !== null;
  const verb = (action: DeploymentAction) => (action === 'Uninstall' ? 'Remove' : 'Install');
  return (
    <div className="flex flex-wrap gap-2">
      {install && <Button variant="primary" size="sm" onClick={() => setOpen({ action: 'Install', many: false })}>Install on a computer</Button>}
      {install && <Button size="sm" onClick={() => setOpen({ action: 'Install', many: true })}>Install on several</Button>}
      {removable && <Button size="sm" onClick={() => setOpen({ action: 'Uninstall', many: false })}>Remove from a computer</Button>}
      {removable && <Button size="sm" onClick={() => setOpen({ action: 'Uninstall', many: true })}>Remove from several</Button>}
      {open && !open.many && <DeployDialog versionId={v.id} action={open.action} title={`${verb(open.action)} version ${v.version}`} onClose={() => setOpen(undefined)} onDeployed={onDone} />}
      {open?.many && <RolloutDialog versionId={v.id} action={open.action} title={`${verb(open.action)} version ${v.version} on several computers`} onClose={() => setOpen(undefined)} onCreated={onDone} />}
    </div>
  );
}

function NextStep({ version: v, act }: { version: PackageVersion; act: (path: string, body?: unknown, message?: string) => Promise<void> }) {
  const [reason, setReason] = useState('');
  const [evidence, setEvidence] = useState('');
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);
  const run = async (fn: () => Promise<void>) => {
    setBusy(true);
    setError(undefined);
    try { await fn(); setReason(''); setEvidence(''); } catch (e) { setError(errorText(e)); } finally { setBusy(false); }
  };
  const signature = v.artifact?.signatureStatus;
  const box = (title: string, children: React.ReactNode) => (
    <section aria-label="Next step" className="grid gap-3 rounded-md border border-line bg-canvas p-4">
      <h3 className="text-sm font-semibold text-ink">Next step: {title}</h3>
      {children}
      {error && <Alert tone="danger">{error}</Alert>}
    </section>
  );
  switch (v.state) {
    case 'Draft':
      return box('security review', <>
        <p className="text-sm text-muted">Requires a clean malware scan with current definitions. A signature that is not valid must be justified in writing; an invalid, revoked or expired signature cannot be accepted.</p>
        {signature !== 'Valid' && (
          <Field label="Why this installer is trustworthy despite its signature result" hint="At least 20 characters, for example where it was downloaded and how the publisher and checksum were confirmed.">
            {(p) => <Textarea {...p} value={reason} maxLength={1000} onChange={(e) => setReason(e.target.value)} />}
          </Field>
        )}
        <div><Button variant="primary" disabled={busy} onClick={() => run(() => act('security-review', { signatureException: reason || null }, 'Security review recorded'))}>Record security review</Button></div>
      </>);
    case 'SecurityReviewed':
      return box('prepare for testing', <>
        <p className="text-sm text-muted">Set the installation settings below, including how a successful installation is verified, then mark the version ready for testing on an isolated computer.</p>
        <div><Button variant="primary" disabled={busy} onClick={() => run(() => act('ready-for-testing', undefined, 'Ready for testing'))}>Mark ready for testing</Button></div>
      </>);
    case 'ReadyForTesting':
      return box('test on an isolated computer', <>
        <p className="text-sm text-muted">Install the version on a test computer with exactly these settings, then record what happened. An installer exit code alone does not prove success: confirm the application and its version.</p>
        <Field label="What was tested and observed" hint="20–4000 characters.">{(p) => <Textarea {...p} value={evidence} maxLength={4000} onChange={(e) => setEvidence(e.target.value)} />}</Field>
        <div className="flex flex-wrap gap-2">
          <Button variant="primary" disabled={busy || evidence.trim().length < 20} onClick={() => run(() => act('test-result', { passed: true, evidence }, 'Test passed'))}>Record test passed</Button>
          <Button variant="danger-outline" disabled={busy || evidence.trim().length < 20} onClick={() => run(() => act('test-result', { passed: false, evidence }, 'Test failure recorded'))}>Record test failed</Button>
        </div>
      </>);
    case 'Tested':
      return box('approval', <>
        <p className="text-sm text-muted">Approval re-checks the stored installer's checksum and locks it. Only management administrators can approve.</p>
        <div>
          <ConfirmDialog trigger={<Button variant="primary">Approve for deployment</Button>} title={`Approve version ${v.version}?`}
            description="Computers can then be sent this installer with exactly these settings. Any later change to the settings or the security evidence withdraws the approval."
            confirmLabel="Approve" onConfirm={() => act('approve', undefined, 'Version approved')} />
        </div>
      </>);
    case 'Approved':
      return box('revoke if needed', <>
        <Field label="Reason for revoking">{(p) => <Input {...p} value={reason} maxLength={1000} onChange={(e) => setReason(e.target.value)} />}</Field>
        <div>
          <ConfirmDialog trigger={<Button variant="danger-outline" disabled={reason.trim().length < 5}>Revoke approval</Button>} title={`Revoke version ${v.version}?`}
            description="No new deployments of this version can be started. This cannot be undone; upload and approve a new version instead." confirmLabel="Revoke" tone="danger"
            onConfirm={async () => { await act('revoke', { reason }, 'Approval revoked'); setReason(''); }} />
        </div>
      </>);
    default:
      return null;
  }
}

function ProfileEditor({ version: v, disabled, onSaved }: { version: PackageVersion; disabled: boolean; onSaved: () => void }) {
  const p = v.profile ?? emptyProfile;
  const [install, setInstall] = useState(joinArguments(p.installArguments));
  const [success, setSuccess] = useState(p.successExitCodes.join(', '));
  const [reboot, setReboot] = useState(p.rebootExitCodes.join(', '));
  const [timeout, setTimeoutMinutes] = useState(String(p.timeoutMinutes));
  const [disk, setDisk] = useState(String(p.minFreeDiskMb));
  const [name, setName] = useState(p.detectionDisplayName ?? '');
  const [expected, setExpected] = useState(p.detectionVersion ?? '');
  const [match, setMatch] = useState(p.detectionVersionMatch);
  const [uninstall, setUninstall] = useState(p.uninstallArguments === null ? '' : joinArguments(p.uninstallArguments));
  const [canUninstall, setCanUninstall] = useState(p.uninstallArguments !== null);
  const [license, setLicense] = useState(p.requiresLicense);
  const [licenseNote, setLicenseNote] = useState(p.licenseNote ?? '');
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);
  const resets = v.state === 'ReadyForTesting' || v.state === 'Tested' || v.state === 'Approved';

  const save = async () => {
    const successCodes = parseCodes(success);
    const rebootCodes = parseCodes(reboot);
    if (!successCodes || !rebootCodes) { setError('Exit codes must be whole numbers separated by commas.'); return; }
    const profile: InstallProfile = {
      installArguments: splitArguments(install), successExitCodes: successCodes, rebootExitCodes: rebootCodes,
      timeoutMinutes: Number(timeout), minFreeDiskMb: Number(disk), detectionDisplayName: name || null, detectionVersion: expected || null,
      detectionVersionMatch: match, uninstallArguments: canUninstall ? splitArguments(uninstall) : null, requiresLicense: license, licenseNote: license ? licenseNote || null : null,
    };
    setBusy(true);
    setError(undefined);
    try { await api.put(`catalog/versions/${v.id}/profile`, profile); toast.success('Installation settings saved'); onSaved(); }
    catch (e) { setError(errorText(e)); }
    finally { setBusy(false); }
  };

  return (
    <details className="rounded-md border border-line" open={v.state === 'SecurityReviewed' || v.state === 'Draft'}>
      <summary className="cursor-pointer px-4 py-3 text-sm font-semibold text-ink">Installation settings</summary>
      <form className="grid gap-4 border-t border-line p-4" onSubmit={(e) => { e.preventDefault(); void save(); }}>
        <fieldset disabled={disabled || busy} className="grid gap-4 md:grid-cols-2">
          <Field className="md:col-span-2" label="Silent install arguments" hint="Passed directly to the installer, without a command shell. Use double quotes around values containing spaces.">
            {(f) => <Input {...f} value={install} onChange={(e) => setInstall(e.target.value)} className="font-mono" />}
          </Field>
          <Field label="Exit codes meaning success">{(f) => <Input {...f} value={success} onChange={(e) => setSuccess(e.target.value)} />}</Field>
          <Field label="Exit codes meaning restart required">{(f) => <Input {...f} value={reboot} onChange={(e) => setReboot(e.target.value)} />}</Field>
          <Field label="Time limit (minutes)">{(f) => <Input {...f} type="number" min={1} max={240} value={timeout} onChange={(e) => setTimeoutMinutes(e.target.value)} />}</Field>
          <Field label="Minimum free disk space (MB)">{(f) => <Input {...f} type="number" min={0} value={disk} onChange={(e) => setDisk(e.target.value)} />}</Field>
          <Field label="Installed application name to verify" hint="As shown in Windows Apps (uninstall registry DisplayName). End with * to match a prefix.">
            {(f) => <Input {...f} value={name} maxLength={200} onChange={(e) => setName(e.target.value)} />}
          </Field>
          <div className="grid grid-cols-[1fr_auto] gap-2">
            <Field label="Expected version">{(f) => <Input {...f} value={expected} maxLength={64} onChange={(e) => setExpected(e.target.value)} />}</Field>
            <Field label="Match">{(f) => <Select {...f} value={match} onChange={(e) => setMatch(e.target.value)}><option value="Exact">Exactly</option><option value="AtLeast">At least</option></Select>}</Field>
          </div>
          <label className="flex items-center gap-2 text-sm md:col-span-2"><input type="checkbox" checked={canUninstall} onChange={(e) => setCanUninstall(e.target.checked)} />Supports silent uninstall</label>
          {canUninstall && (
            <Field className="md:col-span-2" label="Silent uninstall arguments" hint="Passed to the application's registered uninstaller.">
              {(f) => <Input {...f} value={uninstall} onChange={(e) => setUninstall(e.target.value)} className="font-mono" />}
            </Field>
          )}
          <label className="flex items-center gap-2 text-sm md:col-span-2"><input type="checkbox" checked={license} onChange={(e) => setLicense(e.target.checked)} />Requires a licence or activation (leave off for free applications)</label>
          {license && <Field className="md:col-span-2" label="Licence notes">{(f) => <Textarea {...f} value={licenseNote} maxLength={1000} onChange={(e) => setLicenseNote(e.target.value)} />}</Field>}
        </fieldset>
        {resets && !disabled && <Alert tone="warning">Changing these settings withdraws the current {v.state === 'Approved' ? 'approval' : 'test result'}; the version must be tested and approved again.</Alert>}
        {error && <Alert tone="danger">{error}</Alert>}
        {!disabled && <div><Button type="submit" disabled={busy}>Save settings</Button></div>}
      </form>
    </details>
  );
}

/** Adds a version from a catalog installer. The version is pre-filled from the installer's own metadata and can be corrected. */
export function AddVersion({ packageId, artifactId, onDone }: { packageId?: string; artifactId?: string; onDone?: () => void }) {
  const [open, setOpen] = useState(false);
  return (
    <>
      <Button variant={artifactId ? 'primary' : 'secondary'} onClick={() => setOpen(true)}><Plus aria-hidden="true" />{artifactId ? 'Create package version' : 'Add version'}</Button>
      {open && <AddVersionDialog packageId={packageId} artifactId={artifactId} onClose={() => setOpen(false)} onDone={onDone} />}
    </>
  );
}

function AddVersionDialog({ packageId, artifactId, onClose, onDone }: { packageId?: string; artifactId?: string; onClose: () => void; onDone?: () => void }) {
  const catalog = useApi<ArtifactPage>('catalog/artifacts?limit=100', 0);
  const packages = useApi<{ id: string; name: string }[]>('catalog/packages', 0);
  const [artifact, setArtifact] = useState(artifactId ?? '');
  const [target, setTarget] = useState(packageId ?? '');
  const [newName, setNewName] = useState<string>();
  const [newPublisher, setNewPublisher] = useState<string>();
  const [version, setVersion] = useState<string>();
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);
  const chosen = catalog.data?.items.find((a) => a.id === artifact);
  const shownVersion = version ?? (chosen ? field(chosen, 'ProductVersion') ?? field(chosen, 'FileVersion') ?? '' : '');
  const shownName = newName ?? (chosen ? displayName(chosen) : '');
  const shownPublisher = newPublisher ?? (chosen ? field(chosen, 'Publisher') ?? '' : '');

  const submit = async () => {
    setBusy(true);
    setError(undefined);
    try {
      let pkg = target;
      if (!pkg) pkg = (await api.post<{ id: string }>('catalog/packages', { name: shownName, publisher: shownPublisher || null })).id;
      await api.post(`catalog/packages/${pkg}/versions`, { artifactId: artifact, version: shownVersion });
      toast.success('Version added');
      onClose();
      if (onDone) onDone(); else navigate('software', 'packages', pkg);
    } catch (e) { setError(errorText(e)); }
    finally { setBusy(false); }
  };

  return (
    <Dialog open onOpenChange={(o) => { if (!o) onClose(); }} title="Add a package version" description="Values read from the installer are suggestions. Correct them if they are wrong.">
      <form className="grid gap-4" onSubmit={(e) => { e.preventDefault(); void submit(); }}>
        {!artifactId && (
          <Field label="Installer">
            {(p) => (
              <Select {...p} required value={artifact} onChange={(e) => { setArtifact(e.target.value); setVersion(undefined); setNewName(undefined); setNewPublisher(undefined); }}>
                <option value="">Choose an installer…</option>
                {catalog.data?.items.filter((a) => a.state !== 'Rejected').map((a) => <option key={a.id} value={a.id}>{displayName(a)} {field(a, 'ProductVersion') ?? ''} ({a.fileName})</option>)}
              </Select>
            )}
          </Field>
        )}
        {!packageId && (
          <Field label="Package">
            {(p) => (
              <Select {...p} value={target} onChange={(e) => setTarget(e.target.value)}>
                <option value="">New package…</option>
                {packages.data?.map((x) => <option key={x.id} value={x.id}>{x.name}</option>)}
              </Select>
            )}
          </Field>
        )}
        {!packageId && !target && (
          <>
            <Field label="Application name">{(p) => <Input {...p} required maxLength={120} value={shownName} onChange={(e) => setNewName(e.target.value)} />}</Field>
            <Field label="Publisher">{(p) => <Input {...p} maxLength={120} value={shownPublisher} onChange={(e) => setNewPublisher(e.target.value)} />}</Field>
          </>
        )}
        <Field label="Version">{(p) => <Input {...p} required maxLength={64} value={shownVersion} onChange={(e) => setVersion(e.target.value)} />}</Field>
        {error && <Alert tone="danger">{error}</Alert>}
        <div className="flex justify-end gap-2"><Button type="button" onClick={onClose}>Cancel</Button><Button type="submit" variant="primary" disabled={busy || !artifact || !shownVersion.trim()}>Add version</Button></div>
      </form>
    </Dialog>
  );
}
