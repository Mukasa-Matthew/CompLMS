import { Ban, ChevronLeft, KeyRound, Search, ShieldCheck, Trash2 } from 'lucide-react';
import { useState, type FormEvent, type ReactNode } from 'react';
import type { Application, ChangeRow, DeviceDetail as Detail, TelemetryPoint } from '../api';
import { api } from '../api';
import { Legend, LineChart, type Series } from '../components/LineChart';
import { ChangeFeed } from '../features/ChangeFeed';
import { ago, bytes, dateTime, duration, reasonLabel } from '../format';
import { useApi } from '../hooks';
import { cn } from '../lib/cn';
import { link, navigate } from '../router';
import { Badge, HealthBadge } from '../ui/Badge';
import { Button } from '../ui/Button';
import { ConfirmDialog } from '../ui/Dialog';
import { Facts } from '../ui/Facts';
import { Field, Input, Select, Textarea } from '../ui/Field';
import { PageHeader } from '../ui/PageHeader';
import { Panel, PanelBody, TableScroll } from '../ui/Panel';
import { RefreshMeta } from '../ui/RefreshMeta';
import { Alert, EmptyState, ErrorState, Loading } from '../ui/States';
import { StatusBadge } from '../ui/Status';
import { toast } from '../ui/Toaster';
import { Usage } from '../ui/Usage';

type SoftwareResponse = { collectedAt: string | null; applications: Application[] };
type TelemetryResponse = { hours: number; points: TelemetryPoint[] };

const tabs = [
  ['summary', 'Summary'],
  ['hardware', 'Hardware'],
  ['software', 'Software'],
  ['performance', 'Performance'],
  ['changes', 'Changes'],
] as const;

export function DeviceDetail({ id, tab }: { id: string; tab: string }) {
  const selected = tabs.some(([key]) => key === tab) ? tab : 'summary';
  const detail = useApi<Detail>(`devices/${id}`, 30);
  const back = (
    <a href={link('devices')} className="mb-2 inline-flex items-center gap-1 text-sm text-muted no-underline hover:text-ink">
      <ChevronLeft className="size-4" aria-hidden="true" />
      Computers
    </a>
  );

  if (!detail.data) {
    return (
      <>
        {back}
        {detail.error ? <ErrorState message={detail.error} onRetry={detail.reload} /> : <Loading rows={6} />}
      </>
    );
  }

  const d = detail.data;
  const device = d.device;
  return (
    <>
      <PageHeader
        before={back}
        title={
          <span className="flex flex-wrap items-center gap-3">
            {device.hostname}
            <StatusBadge status={device.status} />
          </span>
        }
        description={`${device.location ?? 'No lab'}. Last seen ${ago(device.lastSeenAt)}${device.ipAddress ? ` at ${device.ipAddress}` : ''}.`}
        actions={<RefreshMeta updatedAt={detail.updatedAt} onRefresh={detail.reload} />}
      />
      <ErrorState message={detail.error} onRetry={detail.reload} className="mb-4" />
      <ReEnrollment detail={d} reload={detail.reload} />

      <nav aria-label="Computer sections" className="mb-5 flex gap-1 overflow-x-auto border-b border-line">
        {tabs.map(([key, label]) => (
          <a
            key={key}
            href={link('devices', id, key)}
            aria-current={selected === key ? 'page' : undefined}
            className={cn(
              '-mb-px border-b-2 px-3 py-2 text-sm font-medium whitespace-nowrap no-underline',
              selected === key ? 'border-primary text-primary-strong' : 'border-transparent text-muted hover:text-ink',
            )}
          >
            {label}
          </a>
        ))}
      </nav>

      {selected === 'summary' && <Summary detail={d} reload={detail.reload} />}
      {selected === 'hardware' && <Hardware detail={d} />}
      {selected === 'software' && <SoftwareTab id={id} />}
      {selected === 'performance' && <Performance id={id} />}
      {selected === 'changes' && <ChangesTab id={id} />}
    </>
  );
}

/** Shown while the computer has asked for a new key, or after approval until it reconnects. */
function ReEnrollment({ detail, reload }: { detail: Detail; reload: () => void }) {
  const device = detail.device;
  if (!device.reEnrollmentRequestedAt) return null;
  const approvedUntil = device.reEnrollmentApprovedUntil && new Date(device.reEnrollmentApprovedUntil) > new Date() ? device.reEnrollmentApprovedUntil : null;
  const stillConnecting = !!device.lastHeartbeatAt && new Date(device.lastHeartbeatAt) > new Date(device.reEnrollmentRequestedAt);
  const from = device.reEnrollmentRequestedFromIp ?? 'an unknown address';

  if (approvedUntil) {
    return (
      <Alert tone="info" title="New key approved" className="mb-5">
        The computer receives its new key the next time it connects. The approval lasts until {dateTime(approvedUntil)}.
      </Alert>
    );
  }

  return (
    <Alert
      tone="warning"
      title="This computer asked for a new key"
      className="mb-5"
      action={
        <ConfirmDialog
          trigger={
            <Button size="sm" variant="primary">
              <KeyRound aria-hidden="true" />
              Review and approve
            </Button>
          }
          title={`Give ${device.hostname} a new key?`}
          description={
            <div className="grid gap-2">
              <p>
                Approve only if this computer was reinstalled or lost its key. The approval lasts 24 hours. Requested from {from}
                {device.ipAddress ? `; its last known address is ${device.ipAddress}.` : '.'}
              </p>
              {stillConnecting && <p className="font-medium text-degraded-ink">It is still connecting with its current key, so its key is not lost. Someone else may be asking for its identity.</p>}
            </div>
          }
          confirmLabel="Approve new key"
          onConfirm={async () => {
            await api.post(`devices/${device.id}/approve-reenrollment`);
            toast.success(`Approved a new key for ${device.hostname}`);
            reload();
          }}
        />
      }
    >
      Requested {dateTime(device.reEnrollmentRequestedAt)} from {from}
      {device.ipAddress ? ` (its last known address is ${device.ipAddress})` : ''}.
      {stillConnecting && <strong className="mt-1 block">It is still connecting with its current key. Check before approving.</strong>}
    </Alert>
  );
}

function Summary({ detail, reload }: { detail: Detail; reload: () => void }) {
  const device = detail.device;
  const blocked = device.status === 'blocked';
  return (
    <div className="grid gap-5">
      <Panel>
        <dl className="grid grid-cols-2 divide-line sm:grid-cols-4 sm:divide-x">
          {(
            [
              ['CPU', <Usage key="c" value={device.status === 'offline' ? null : device.cpuPercent} label="CPU" />],
              ['Memory', <Usage key="m" value={device.status === 'offline' ? null : device.memoryPercent} label="Memory" />],
              ['Fullest drive', <Usage key="d" value={device.maxDiskUsagePercent} label="Fullest drive" />],
              ['Disk health', <HealthBadge key="h" health={device.diskHealth} />],
            ] as [string, ReactNode][]
          ).map(([label, value]) => (
            <div key={label} className="grid gap-1.5 px-4 py-3">
              <dt className="text-xs text-muted">{label}</dt>
              <dd>{value}</dd>
            </div>
          ))}
        </dl>
      </Panel>

      {device.statusReasons.length > 0 && (
        <Alert tone="warning" title="Needs attention">
          {device.statusReasons.map(reasonLabel).join('. ')}.
        </Alert>
      )}

      <div className="grid gap-5 xl:grid-cols-[3fr_2fr]">
        <Panel title="Computer identity">
          <PanelBody>
            <Facts
              items={[
                ['Manufacturer', device.manufacturer],
                ['Model', device.model],
                ['Serial number', device.serialNumber && <span className="font-mono text-xs">{device.serialNumber}</span>],
                ['Windows', device.osName],
                ['Version', device.osVersion],
                ['IP address', device.ipAddress && <span className="font-mono text-xs">{device.ipAddress}</span>],
                ['MAC address', detail.primaryMacAddress && <span className="font-mono text-xs">{detail.primaryMacAddress}</span>],
                ['Agent version', device.agentVersion],
                ['Uptime', duration(detail.uptimeSeconds)],
                ['Enrolled', dateTime(detail.enrolledAt)],
                ['Last inventory', detail.hardware ? ago(detail.hardware.collectedAt) : 'Never'],
                ['Installed applications', detail.softwareCount],
              ]}
            />
          </PanelBody>
        </Panel>

        <div className="grid content-start gap-5">
          <Organise detail={detail} reload={reload} />
          <Panel title="Administration">
            <ul className="divide-y divide-line">
              <AdminRow title={blocked ? 'Allow reports' : 'Block reports'} text={blocked ? 'Let this computer send data again.' : 'Reject reports and enrolment from this computer until it is unblocked.'}>
                <ConfirmDialog
                  trigger={
                    <Button size="sm" variant={blocked ? 'secondary' : 'danger-outline'}>
                      {blocked ? <ShieldCheck aria-hidden="true" /> : <Ban aria-hidden="true" />}
                      {blocked ? 'Unblock' : 'Block'}
                    </Button>
                  }
                  title={blocked ? `Unblock ${device.hostname}?` : `Block ${device.hostname}?`}
                  description={blocked ? 'It can send reports again straight away.' : 'Its reports are rejected until you unblock it. Its history is kept.'}
                  confirmLabel={blocked ? 'Unblock' : 'Block computer'}
                  tone={blocked ? 'primary' : 'danger'}
                  onConfirm={async () => {
                    await api.post(`devices/${device.id}/${blocked ? 'unblock' : 'block'}`);
                    toast.success(blocked ? `${device.hostname} unblocked` : `${device.hostname} blocked`);
                    reload();
                  }}
                />
              </AdminRow>
              <AdminRow title="Delete computer" text="Permanently removes its inventory, telemetry and change history.">
                <ConfirmDialog
                  trigger={
                    <Button size="sm" variant="danger-outline">
                      <Trash2 aria-hidden="true" />
                      Delete
                    </Button>
                  }
                  title={`Delete ${device.hostname}?`}
                  description="This permanently removes the computer and all of its data. If the agent is still installed, the computer must be enrolled again to report."
                  confirmLabel="Delete computer"
                  tone="danger"
                  onConfirm={async () => {
                    await api.del(`devices/${device.id}`);
                    toast.success(`${device.hostname} deleted`);
                    navigate('devices');
                  }}
                />
              </AdminRow>
            </ul>
          </Panel>
        </div>
      </div>
    </div>
  );
}

function AdminRow({ title, text, children }: { title: string; text: string; children: ReactNode }) {
  return (
    <li className="flex flex-wrap items-center justify-between gap-3 px-4 py-3">
      <div className="min-w-0 flex-1">
        <p className="font-medium">{title}</p>
        <p className="text-sm text-muted">{text}</p>
      </div>
      {children}
    </li>
  );
}

function Organise({ detail, reload }: { detail: Detail; reload: () => void }) {
  const [location, setLocation] = useState(detail.device.location ?? '');
  const [notes, setNotes] = useState(detail.notes ?? '');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string>();

  const save = async (e: FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setError(undefined);
    try {
      await api.patch(`devices/${detail.device.id}`, { location, notes });
      toast.success('Changes saved');
      reload();
    } catch (x) {
      setError(x instanceof Error ? x.message : String(x));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Panel title="Lab and notes">
      <form onSubmit={save} className="grid gap-4 p-4">
        {error && <Alert tone="danger">{error}</Alert>}
        <Field label="Lab" hint="Computers with the same lab are grouped together.">
          {(p) => <Input {...p} value={location} onChange={(e) => setLocation(e.target.value)} maxLength={100} placeholder="For example, Main Lab 1" />}
        </Field>
        <Field label="Notes">{(p) => <Textarea {...p} value={notes} onChange={(e) => setNotes(e.target.value)} maxLength={2000} />}</Field>
        <div>
          <Button type="submit" variant="primary" disabled={busy}>
            {busy ? 'Saving…' : 'Save changes'}
          </Button>
        </div>
      </form>
    </Panel>
  );
}

function DataTable({ label, headers, children }: { label: string; headers: string[]; children: ReactNode }) {
  return (
    <TableScroll label={label}>
      <table className="data-table">
        <thead>
          <tr>
            {headers.map((h) => (
              <th key={h} scope="col">
                {h}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>{children}</tbody>
      </table>
    </TableScroll>
  );
}

const mono = (v: string | null | undefined) => (v ? <span className="font-mono text-xs">{v}</span> : '—');

function Hardware({ detail }: { detail: Detail }) {
  const h = detail.hardware;
  if (!h) {
    return (
      <Panel>
        <EmptyState title="No hardware inventory yet">This computer has not sent hardware information. It usually arrives within a few minutes of enrolling.</EmptyState>
      </Panel>
    );
  }
  const x = h.data;
  const volumes = x.storage?.volumes ?? [];
  const disks = x.storage?.physicalDisks ?? [];
  const adapters = x.network?.adapters ?? [];
  const modules = x.memory?.modules ?? [];
  return (
    <div className="grid gap-5">
      <p className="text-sm text-muted">
        Inventory collected {dateTime(h.collectedAt)}, received {ago(h.receivedAt)}.
      </p>
      {h.issues.length > 0 && (
        <Alert tone="warning" title="Some details could not be collected">
          {h.issues.map((i) => `${i.component}: ${i.message}`).join('. ')}
        </Alert>
      )}
      <div className="grid gap-5 lg:grid-cols-3">
        <Panel title="System">
          <PanelBody>
            <Facts items={[['Manufacturer', x.computer?.manufacturer], ['Model', x.computer?.model], ['Family', x.computer?.systemFamily], ['Serial number', mono(x.computer?.serialNumber)], ['BIOS', x.computer?.biosVersion], ['Architecture', x.computer?.architecture]]} />
          </PanelBody>
        </Panel>
        <Panel title="Processor">
          <PanelBody>
            <Facts items={[['Name', x.processor?.name], ['Manufacturer', x.processor?.manufacturer], ['Sockets', x.processor?.socketCount], ['Physical cores', x.processor?.physicalCores], ['Logical processors', x.processor?.logicalProcessors], ['Maximum speed', x.processor?.maxClockSpeedMhz ? `${x.processor.maxClockSpeedMhz} MHz` : null]]} />
          </PanelBody>
        </Panel>
        <Panel title="Windows">
          <PanelBody>
            <Facts items={[['Name', x.operatingSystem?.name], ['Edition', x.operatingSystem?.edition], ['Display version', x.operatingSystem?.displayVersion], ['Version', x.operatingSystem?.version], ['Build', x.operatingSystem?.buildNumber], ['Installed', dateTime(x.operatingSystem?.installDateUtc)], ['Last boot', dateTime(x.operatingSystem?.lastBootUtc)]]} />
          </PanelBody>
        </Panel>
      </div>
      <Panel title={`Memory, ${bytes(x.memory?.totalBytes)} in total`}>
        <DataTable label="Memory modules" headers={['Slot', 'Capacity', 'Type', 'Speed', 'Manufacturer', 'Part number']}>
          {modules.length ? (
            modules.map((m, i) => (
              <tr key={i}>
                <td>{m.slot ?? m.bankLabel ?? `Module ${i + 1}`}</td>
                <td>{bytes(m.capacityBytes)}</td>
                <td>{m.memoryType ?? '—'}</td>
                <td>{(m.configuredSpeedMhz ?? m.speedMhz) ? `${m.configuredSpeedMhz ?? m.speedMhz} MHz` : '—'}</td>
                <td>{m.manufacturer ?? '—'}</td>
                <td>{mono(m.partNumber)}</td>
              </tr>
            ))
          ) : (
            <tr>
              <td colSpan={6} className="text-muted">
                Module details are not available on this computer.
              </td>
            </tr>
          )}
        </DataTable>
      </Panel>
      <Panel title="Storage volumes">
        <DataTable label="Storage volumes" headers={['Drive', 'Label', 'File system', 'Capacity', 'Free', 'Used']}>
          {volumes.map((v, i) => (
            <tr key={`${v.name}-${i}`}>
              <td className="font-medium">{v.name}</td>
              <td>{v.label ?? '—'}</td>
              <td>{v.fileSystem ?? '—'}</td>
              <td>{bytes(v.totalBytes)}</td>
              <td>{bytes(v.freeBytes)}</td>
              <td>
                <Usage value={v.usagePercent} label={`Drive ${v.name}`} />
              </td>
            </tr>
          ))}
        </DataTable>
      </Panel>
      <Panel title="Physical disks">
        <DataTable label="Physical disks" headers={['Model', 'Serial number', 'Capacity', 'Media', 'Connection', 'Health']}>
          {disks.map((disk, i) => (
            <tr key={i}>
              <td className="font-medium">{disk.model ?? `Disk ${i + 1}`}</td>
              <td>{mono(disk.serialNumber)}</td>
              <td>{bytes(disk.sizeBytes)}</td>
              <td>{disk.mediaType ?? '—'}</td>
              <td>{disk.busType ?? '—'}</td>
              <td>
                <HealthBadge health={disk.healthStatus} />
              </td>
            </tr>
          ))}
        </DataTable>
      </Panel>
      <Panel title="Network adapters">
        <DataTable label="Network adapters" headers={['Adapter', 'Status', 'IP addresses', 'MAC address', 'Speed', 'Gateway']}>
          {adapters.map((a, i) => (
            <tr key={`${a.name}-${i}`}>
              <td>
                <div className="font-medium">
                  {a.name}
                  {a.isPrimary && (
                    <Badge tone="info" className="ml-2">
                      Primary
                    </Badge>
                  )}
                </div>
                <div className="text-xs text-muted">{a.description}</div>
              </td>
              <td>{a.status ?? '—'}</td>
              <td>{mono(a.ipv4Addresses?.map((ip) => ip.address).join(', '))}</td>
              <td>{mono(a.macAddress)}</td>
              <td>{a.speedMbps ? `${a.speedMbps.toLocaleString()} Mbps` : '—'}</td>
              <td>{mono(a.gateways?.join(', '))}</td>
            </tr>
          ))}
        </DataTable>
      </Panel>
    </div>
  );
}

function SoftwareTab({ id }: { id: string }) {
  const { data, error, reload } = useApi<SoftwareResponse>(`devices/${id}/software`);
  const [filter, setFilter] = useState('');
  const term = filter.trim().toLowerCase();
  const apps = data?.applications.filter((a) => !term || a.name.toLowerCase().includes(term) || (a.publisher ?? '').toLowerCase().includes(term)) ?? [];
  return (
    <Panel
      title="Installed applications"
      description={data?.collectedAt ? `${data.applications.length.toLocaleString()} applications, collected ${ago(data.collectedAt)}.` : undefined}
      actions={
        data && data.applications.length > 0 && (
          <div className="relative w-64">
            <Search className="pointer-events-none absolute top-1/2 left-2.5 size-4 -translate-y-1/2 text-muted" aria-hidden="true" />
            <Input type="search" aria-label="Filter applications" placeholder="Filter by name or publisher" value={filter} onChange={(e) => setFilter(e.target.value)} className="pl-8" />
          </div>
        )
      }
    >
      <ErrorState message={error} onRetry={reload} className="m-4" />
      {!data ? (
        !error && <Loading />
      ) : data.applications.length === 0 ? (
        <EmptyState title="No applications reported">The software list arrives with the next inventory scan.</EmptyState>
      ) : apps.length === 0 ? (
        <EmptyState title="No applications match" />
      ) : (
        <DataTable label="Installed applications" headers={['Name', 'Version', 'Publisher', 'Installed for']}>
          {apps.map((a, i) => (
            <tr key={`${a.name}-${i}`}>
              <td className="font-medium">{a.name}</td>
              <td>{a.version ?? '—'}</td>
              <td>{a.publisher ?? '—'}</td>
              <td>{a.scope ?? '—'}</td>
            </tr>
          ))}
        </DataTable>
      )}
    </Panel>
  );
}

const seriesColors = { cpu: '#2563eb', memory: '#7c3aed', disk: '#0e7490' };

function Performance({ id }: { id: string }) {
  const [hours, setHours] = useState(24);
  const { data, error, reload } = useApi<TelemetryResponse>(`devices/${id}/telemetry?hours=${hours}`, 30);
  const series: Series[] = [
    { key: 'cpu', label: 'CPU', color: seriesColors.cpu, values: data?.points.map((p) => p.cpu) ?? [] },
    { key: 'memory', label: 'Memory', color: seriesColors.memory, values: data?.points.map((p) => p.memory) ?? [] },
    { key: 'disk', label: 'Fullest drive', color: seriesColors.disk, values: data?.points.map((p) => p.disk) ?? [] },
  ];
  return (
    <Panel
      title="Performance"
      actions={
        <Select aria-label="Period" value={hours} onChange={(e) => setHours(Number(e.target.value))} className="w-auto">
          <option value={24}>Last 24 hours</option>
          <option value={168}>Last 7 days</option>
          <option value={720}>Last 30 days</option>
        </Select>
      }
    >
      <PanelBody className="grid gap-4">
        <ErrorState message={error} onRetry={reload} />
        {!data ? (
          !error && <Loading />
        ) : data.points.length === 0 ? (
          <EmptyState title="No performance data in this period">The computer sends readings while it is switched on.</EmptyState>
        ) : (
          <>
            <Legend series={series} />
            <LineChart times={data.points.map((p) => new Date(p.timestamp).getTime())} series={series} />
          </>
        )}
      </PanelBody>
    </Panel>
  );
}

function ChangesTab({ id }: { id: string }) {
  const { data, error, reload } = useApi<ChangeRow[]>(`devices/${id}/changes`);
  return (
    <Panel title="Changes on this computer">
      <ErrorState message={error} onRetry={reload} className="m-4" />
      {!data ? !error && <Loading /> : <ChangeFeed changes={data} showDevice={false} />}
    </Panel>
  );
}
