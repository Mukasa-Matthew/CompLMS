import { KeyRound } from 'lucide-react';
import type { DeviceRow, Overview as OverviewData } from '../api';
import { ChangeFeed } from '../features/ChangeFeed';
import { LabMap } from '../features/LabMap';
import type { MapEntry } from '../features/labMap';
import { ago, reasonLabel } from '../format';
import { cn } from '../lib/cn';
import { useApi } from '../hooks';
import { link } from '../router';
import { Badge } from '../ui/Badge';
import { PageHeader } from '../ui/PageHeader';
import { Panel, PanelBody } from '../ui/Panel';
import { RefreshMeta } from '../ui/RefreshMeta';
import { EmptyState, ErrorState, Loading } from '../ui/States';
import { StatusBadge, StatusGlyph, type Status } from '../ui/Status';
import { Usage } from '../ui/Usage';

export function Overview() {
  const overview = useApi<OverviewData>('overview', 30);
  const map = useApi<MapEntry[]>('devices/map', 30);
  const refresh = () => {
    overview.reload();
    map.reload();
  };
  const data = overview.data;

  return (
    <>
      <PageHeader title="Overview" description="Live status of every computer running the LabMonitor agent. Refreshes every 30 seconds." actions={<RefreshMeta updatedAt={overview.updatedAt} onRefresh={refresh} />} />
      <ErrorState message={overview.error} onRetry={refresh} className="mb-4" />
      {!data ? (
        !overview.error && <Loading rows={6} />
      ) : data.total === 0 ? (
        <GettingStarted />
      ) : (
        <div className="grid gap-5">
          <Counts data={data} />
          <Panel title="Lab map" description="Every computer, grouped by lab. Hover a tile to see the computer; select it to open it.">
            {map.data ? <LabMap entries={map.data} /> : map.error ? <ErrorState message={map.error} onRetry={map.reload} className="m-4" /> : <Loading />}
          </Panel>
          <div className="grid gap-5 xl:grid-cols-2">
            <NeedsAttention attention={data.attention} requests={data.reEnrollmentRequests ?? []} />
            <Panel title="Recent changes" actions={<a href={link('changes')} className="text-sm">All changes</a>}>
              <ChangeFeed changes={data.recentChanges} />
            </Panel>
          </div>
        </div>
      )}
    </>
  );
}

function Counts({ data }: { data: OverviewData }) {
  const devices = link('devices');
  const items: { label: string; value: number; href?: string; status?: Status; alert?: boolean }[] = [
    { label: 'Computers', value: data.total, href: devices },
    { label: 'Online', value: data.online, href: `${devices}?status=online`, status: 'online' },
    { label: 'Need attention', value: data.degraded, href: `${devices}?status=degraded`, status: 'degraded' },
    { label: 'Offline', value: data.offline, href: `${devices}?status=offline`, status: 'offline' },
    { label: 'Blocked', value: data.blocked, href: `${devices}?status=blocked`, status: 'blocked' },
    { label: 'Disk health warnings', value: data.diskWarnings, alert: data.diskWarnings > 0 },
    { label: 'Drives over 90% full', value: data.lowDiskSpace, alert: data.lowDiskSpace > 0 },
  ];
  return (
    <section aria-label="Counts" className="grid grid-cols-2 overflow-hidden rounded-lg border border-line bg-line sm:grid-cols-4 xl:grid-cols-7" style={{ gap: 1 }}>
      {items.map((item) => {
        const body = (
          <>
            <span className="flex items-center gap-1.5 text-xs text-muted">
              {item.status && <StatusGlyph status={item.status} />}
              {item.label}
            </span>
            <span className={cn('text-2xl font-semibold tracking-[-0.02em] tabular-nums', item.alert ? 'text-offline-ink' : 'text-ink')}>{item.value.toLocaleString()}</span>
          </>
        );
        const className = 'grid gap-1 bg-surface px-4 py-3';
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

function problem(d: DeviceRow): string {
  if (d.status === 'offline') return `Last seen ${ago(d.lastSeenAt)}`;
  const reasons = [...d.statusReasons.map(reasonLabel), ...(d.diskHealth === 'Warning' || d.diskHealth === 'Unhealthy' ? [`Disk health: ${d.diskHealth}`] : [])];
  if (reasons.length) return reasons.join('; ');
  return d.maxDiskUsagePercent !== null && d.maxDiskUsagePercent >= 90 ? 'A drive is almost full' : '';
}

function NeedsAttention({ attention, requests }: { attention: DeviceRow[]; requests: DeviceRow[] }) {
  const empty = attention.length === 0 && requests.length === 0;
  return (
    <Panel title="Needs attention" actions={<a href={link('devices')} className="text-sm">All computers</a>}>
      {empty ? (
        <EmptyState title="All good">Every computer is online and healthy, and none is waiting for approval.</EmptyState>
      ) : (
        <ul className="divide-y divide-line">
          {requests.map((d) => (
            <li key={`r-${d.id}`} className="flex flex-wrap items-center gap-x-3 gap-y-1 px-4 py-3">
              <KeyRound className="size-4 text-degraded-ink" aria-hidden="true" />
              <div className="min-w-0 flex-1">
                <a href={link('devices', d.id)} className="font-medium">
                  {d.hostname}
                </a>
                <p className="text-xs text-muted">
                  Asked for a new key {ago(d.reEnrollmentRequestedAt)}
                  {d.reEnrollmentRequestedFromIp && ` from ${d.reEnrollmentRequestedFromIp}`}
                </p>
              </div>
              <Badge tone="warning">Needs approval</Badge>
            </li>
          ))}
          {attention.map((d) => (
            <li key={d.id} className="grid grid-cols-[1fr_auto] items-center gap-x-3 gap-y-1 px-4 py-3 sm:grid-cols-[minmax(0,1fr)_auto_7rem]">
              <div className="min-w-0">
                <a href={link('devices', d.id)} className="font-medium">
                  {d.hostname}
                </a>
                <p className="truncate text-xs text-muted">
                  {d.location ?? 'No location'}
                  {problem(d) && <span>. {problem(d)}</span>}
                </p>
              </div>
              <StatusBadge status={d.status} />
              <div className="hidden sm:block">{d.status !== 'offline' && <Usage value={d.maxDiskUsagePercent} label="Fullest drive" />}</div>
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
