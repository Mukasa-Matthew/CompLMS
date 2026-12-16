import { AlertTriangle, ChevronRight, CircleCheck, CircleOff, Database, HardDrive, KeyRound, Monitor, MonitorOff, Shield, Wifi } from 'lucide-react';
import { useState } from 'react';
import type { DevicePage, DeviceRow, Overview as OverviewData } from '../api';
import { ChangeFeed } from '../features/ChangeFeed';
import { AvailabilityTrends } from '../features/AvailabilityTrends';
import { LabMap } from '../features/LabMap';
import type { MapEntry } from '../features/labMap';
import { ago, reasonLabel } from '../format';
import { cn } from '../lib/cn';
import { useApi } from '../hooks';
import { link } from '../router';
import { Badge } from '../ui/Badge';
import { PageHeader } from '../ui/PageHeader';
import { Panel, PanelBody, TableScroll } from '../ui/Panel';
import { EmptyState, ErrorState, Loading } from '../ui/States';
import { StatusBadge, type Status } from '../ui/Status';
import { Usage } from '../ui/Usage';
import { OperatingSystemIcon } from '../ui/InventoryIcons';

export function Overview() {
  const [refreshVersion, setRefreshVersion] = useState(0);
  const overview = useApi<OverviewData>('overview', 30);
  const map = useApi<MapEntry[]>('devices/map', 30);
  const computers = useApi<DevicePage>('devices?limit=8&offset=0&sort=lastSeen&dir=desc', 30);
  const refresh = () => {
    overview.reload();
    map.reload();
    computers.reload();
    setRefreshVersion((v) => v + 1);
  };
  const data = overview.data;

  return (
    <>
      <PageHeader title="Overview" />
      <ErrorState message={overview.error} onRetry={refresh} className="mb-4" />
      {!data ? (
        !overview.error && <Loading rows={6} />
      ) : data.total === 0 ? (
        <GettingStarted />
      ) : (
        <div className="grid gap-4">
          <Counts data={data} />
          <div className="grid gap-4 xl:grid-cols-[3fr_2fr]"><Panel className="h-full" title="Lab map" description="Explore your labs and open a computer to see its details.">
            {map.data ? <LabMap entries={map.data} /> : map.error ? <ErrorState message={map.error} onRetry={map.reload} className="m-4" /> : <Loading />}
          </Panel><ComputerHealth data={data} /></div>
          <div className="grid gap-4 xl:grid-cols-3">
            <AvailabilityTrends refreshVersion={refreshVersion} />
            <NeedsAttention attention={data.attention} requests={data.reEnrollmentRequests ?? []} />
            <Panel className="h-full" title="Recent changes" actions={<a href={link('changes')} className="text-sm">All changes</a>}>
              <ChangeFeed changes={data.recentChanges} />
            </Panel>
          </div>
          <LiveComputers data={computers.data} error={computers.error} reload={computers.reload} />
        </div>
      )}
    </>
  );
}

function Counts({ data }: { data: OverviewData }) {
  const devices = link('devices');
  const items: { label: string; value: number; href?: string; status?: Status; icon: typeof Monitor; accent: string; surface: string }[] = [
    { label: 'Total computers', value: data.total, href: devices, icon: Monitor, accent: 'bg-primary-soft text-primary', surface: 'bg-primary-soft/50' },
    { label: 'Online', value: data.online, href: `${devices}?status=online`, status: 'online', icon: Wifi, accent: 'bg-online-soft text-online-ink', surface: 'bg-online-soft/60' },
    { label: 'Need attention', value: data.degraded, href: `${devices}?status=degraded`, status: 'degraded', icon: AlertTriangle, accent: 'bg-degraded-soft text-degraded-ink', surface: 'bg-degraded-soft/60' },
    { label: 'Offline', value: data.offline, href: `${devices}?status=offline`, status: 'offline', icon: CircleOff, accent: 'bg-offline-soft text-offline-ink', surface: 'bg-offline-soft/60' },
    { label: 'Blocked', value: data.blocked, href: `${devices}?status=blocked`, status: 'blocked', icon: Shield, accent: 'bg-blocked-soft text-blocked-ink', surface: 'bg-blocked-soft/60' },
    { label: 'Disk health warnings', value: data.diskWarnings, icon: HardDrive, accent: 'bg-primary-soft text-primary', surface: 'bg-primary-soft/50' },
    { label: 'Drives over 90% full', value: data.lowDiskSpace, icon: Database, accent: 'bg-primary-soft text-primary', surface: 'bg-primary-soft/50' },
  ];
  return (
    <section aria-label="Counts" className="grid grid-cols-2 gap-4 sm:grid-cols-4 2xl:grid-cols-7">
      {items.map((item) => {
        const body = (
          <>
            <div className="flex items-start gap-3"><span className={cn('grid size-12 shrink-0 place-items-center rounded-lg', item.accent)}><item.icon className="size-6" aria-hidden="true" /></span><div className="min-w-0"><span className="block min-h-8 text-sm leading-snug font-medium text-muted">{item.label}</span><span className="text-3xl leading-none font-semibold tracking-[-0.04em] tabular-nums text-ink">{item.value.toLocaleString()}</span>{item.status && <span className="ml-2 text-xs text-muted">{data.total ? (item.value / data.total * 100).toFixed(1) : '0.0'}%</span>}</div></div>
          </>
        );
        const className = cn('min-w-0 rounded-lg border border-line p-4 shadow-sm', item.surface);
        return item.href ? (
          <a key={item.label} href={item.href} className={cn(className, 'no-underline hover:bg-subtle')}>
            {body}
          </a>
        ) : (
          <div key={item.label} className={className}>
            {body}
          </div>
        );
      })}
    </section>
  );
}

function ComputerHealth({ data }: { data: OverviewData }) {
  const segments = [
    { label: 'Online', value: data.online, color: 'var(--color-online)' },
    { label: 'Needs attention', value: data.degraded, color: 'var(--color-degraded)' },
    { label: 'Offline', value: data.offline, color: 'var(--color-offline)' },
    { label: 'Blocked', value: data.blocked, color: 'var(--color-blocked)' },
  ];
  let offset = 0;
  return <Panel className="h-full" title="Computer health" description="Current status of monitored computers."><div className="flex flex-wrap items-center justify-center gap-6 p-5">
    <div className="relative grid size-36 shrink-0 place-items-center"><svg viewBox="0 0 100 100" className="size-full -rotate-90" aria-hidden="true"><circle cx="50" cy="50" r="40" fill="none" stroke="var(--color-line)" strokeWidth="10" />{segments.map((segment) => { const share = data.total ? segment.value / data.total * 100 : 0; const start = offset; offset += share; return <circle key={segment.label} cx="50" cy="50" r="40" pathLength="100" fill="none" stroke={segment.color} strokeWidth="10" strokeDasharray={`${share} ${100 - share}`} strokeDashoffset={-start} />; })}</svg><div className="absolute text-center"><p className="text-xl font-semibold text-ink">{data.total ? (data.online / data.total * 100).toFixed(1) : '0.0'}%</p><p className="text-xs text-muted">Online</p></div></div>
    <ul className="grid min-w-44 flex-1 gap-2">{segments.map((s) => <li key={s.label} className="flex items-center gap-2 text-xs"><svg width="10" height="10" aria-hidden="true"><circle cx="5" cy="5" r="4" fill={s.color} /></svg><span className="flex-1 text-muted">{s.label}</span><span className="font-semibold tabular-nums">{s.value} ({data.total ? (s.value / data.total * 100).toFixed(1) : '0.0'}%)</span></li>)}</ul>
  </div></Panel>;
}

function LiveComputers({ data, error, reload }: { data?: DevicePage; error?: string; reload: () => void }) {
  return <Panel title="Live computers" description="Recently active computers. Select a name to view details." actions={<a href={link('devices')} className="text-sm">View all computers</a>}>
    {error && <ErrorState message={error} onRetry={reload} className="m-4" />}
    {!data ? !error && <Loading /> : data.rows.length === 0 ? <EmptyState title="No computers yet">Computers appear here once they report.</EmptyState> : <TableScroll label="Live computers"><table className="data-table"><thead><tr><th scope="col">Computer</th><th scope="col">Lab</th><th scope="col">Status</th><th scope="col">CPU</th><th scope="col">Memory</th><th scope="col">Fullest drive</th><th scope="col">Operating system</th><th scope="col">Last seen</th></tr></thead><tbody>{data.rows.map((d) => <tr key={d.id}><td><a className="font-medium" href={link('devices', d.id)}>{d.hostname}</a></td><td>{d.location ?? '—'}</td><td><StatusBadge status={d.status} /></td><td><Usage value={d.status === 'offline' ? null : d.cpuPercent} /></td><td><Usage value={d.status === 'offline' ? null : d.memoryPercent} /></td><td><Usage value={d.maxDiskUsagePercent} /></td><td><span className="flex items-center gap-2"><OperatingSystemIcon name={d.osName} version={d.osVersion} />{[d.osName, d.osVersion].filter(Boolean).join(' ') || '—'}</span></td><td className="whitespace-nowrap">{ago(d.lastSeenAt)}</td></tr>)}</tbody></table></TableScroll>}
  </Panel>;
}

function problem(d: DeviceRow): string {
  if (d.status === 'offline') return `Last seen ${ago(d.lastSeenAt)}`;
  const reasons = [...d.statusReasons.map(reasonLabel), ...(d.diskHealth === 'Warning' || d.diskHealth === 'Unhealthy' ? [`Disk health: ${d.diskHealth}`] : [])];
  if (reasons.length) return reasons.join('; ');
  return d.maxDiskUsagePercent !== null && d.maxDiskUsagePercent >= 90 ? 'A drive is almost full' : '';
}

function NeedsAttention({ attention, requests }: { attention: DeviceRow[]; requests: DeviceRow[] }) {
  const empty = attention.length === 0 && requests.length === 0;
  return (
    <Panel className="h-full" title={<span className="inline-flex items-center gap-2"><span className="grid size-8 place-items-center rounded-md bg-degraded-soft text-degraded-ink"><AlertTriangle className="size-4" aria-hidden="true" /></span>Needs attention</span>} actions={<a href={link('devices')} className="text-sm">All computers</a>}>
      {empty ? (
        <EmptyState title="All good"><CircleCheck className="mx-auto mb-2 size-8 text-online-ink" aria-hidden="true" />No monitored computers currently need attention.</EmptyState>
      ) : (
        <ul className="grid gap-2 p-4">
          {requests.map((d) => (
            <li key={`r-${d.id}`} className="flex items-center gap-3 rounded-md border border-line bg-subtle p-3">
              <span className="grid size-10 shrink-0 place-items-center rounded-md bg-degraded-soft text-degraded-ink"><KeyRound className="size-5" aria-hidden="true" /></span>
              <div className="min-w-0 flex-1">
                <a href={link('devices', d.id)} className="font-medium">
                  {d.hostname}
                </a>
                <p className="mt-1 text-xs text-muted">
                  Asked for a new key {ago(d.reEnrollmentRequestedAt)}
                  {d.reEnrollmentRequestedFromIp && ` from ${d.reEnrollmentRequestedFromIp}`}
                </p>
              </div>
              <Badge tone="warning">Needs approval</Badge>
            </li>
          ))}
          {attention.map((d) => (
            <li key={d.id} className="flex items-center gap-3 rounded-md border border-line bg-subtle p-3">
              <span className={cn('grid size-10 shrink-0 place-items-center rounded-md', d.status === 'offline' ? 'bg-offline-soft text-offline-ink' : 'bg-degraded-soft text-degraded-ink')}>
                {d.status === 'offline' ? <MonitorOff className="size-5" aria-hidden="true" /> : <AlertTriangle className="size-5" aria-hidden="true" />}
              </span>
              <div className="min-w-0 flex-1">
                <a href={link('devices', d.id)} className="font-medium">
                  {d.hostname}
                </a>
                <p className="mt-1 break-words text-xs text-muted">
                  {d.location ?? 'No location'}
                  {problem(d) && <span>. {problem(d)}</span>}
                </p>
              </div>
              <StatusBadge status={d.status} />
              <a href={link('devices', d.id)} aria-label={`View ${d.hostname}`} className="grid size-8 shrink-0 place-items-center rounded-md text-muted hover:bg-primary-soft hover:text-primary"><ChevronRight className="size-4" aria-hidden="true" /></a>
            </li>
          ))}
        </ul>
      )}
    </Panel>
  );
}

function GettingStarted() {
  return (
    <Panel title="Add your first computers">
      <PanelBody className="grid gap-3">
        <p>No computers have reported yet. Setting up a lab takes three steps:</p>
        <ol className="grid list-decimal gap-1.5 pl-5">
          <li>
            Go to <a href={link('settings', 'enrollment')}>Settings</a> and create an enrollment code for the lab.
          </li>
          <li>On each lab PC, run the LabMonitor installer as Administrator and enter that code once.</li>
          <li>The PC appears here within a minute and keeps reporting automatically.</li>
        </ol>
      </PanelBody>
    </Panel>
  );
}
