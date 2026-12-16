import { AlertTriangle, ArrowDown, ArrowUp, ChevronLeft, ChevronRight, CircleOff, Columns3, Monitor, Search, Shield, Wifi } from 'lucide-react';
import { DropdownMenu } from 'radix-ui';
import { useEffect, useState, type ReactNode } from 'react';
import type { DevicePage, DeviceRow, Overview } from '../api';
import { apiPath, currentQuery, PAGE_SIZE, toHash, type DeviceQuery, type SortKey } from '../features/deviceQuery';
import { ago, dateTime } from '../format';
import { useApi } from '../hooks';
import { link, navigate } from '../router';
import { Badge, HealthBadge } from '../ui/Badge';
import { Button } from '../ui/Button';
import { Input, Select } from '../ui/Field';
import { LabOperationsMenu } from '../features/OperationDialog';
import { PageHeader } from '../ui/PageHeader';
import { Panel, TableScroll } from '../ui/Panel';
import { RefreshMeta } from '../ui/RefreshMeta';
import { EmptyState, ErrorState, Loading } from '../ui/States';
import { StatusBadge } from '../ui/Status';
import { Usage } from '../ui/Usage';
import { StatCard } from '../ui/StatCard';
import { OperatingSystemIcon } from '../ui/InventoryIcons';

type ColumnKey = 'status' | 'model' | 'windows' | 'ip' | 'cpu' | 'memory' | 'disk' | 'health' | 'lastSeen';

interface Column {
  key: ColumnKey;
  label: string;
  sort?: SortKey;
  cell: (d: DeviceRow) => ReactNode;
}

const columns: Column[] = [
  { key: 'status', label: 'Status', sort: 'status', cell: (d) => <StatusBadge status={d.status} /> },
  { key: 'model', label: 'Model', cell: (d) => <TwoLine top={d.model} bottom={d.manufacturer} /> },
  { key: 'windows', label: 'Windows', cell: (d) => <span className="flex items-center gap-2"><OperatingSystemIcon name={d.osName} version={d.osVersion} /><TwoLine top={d.osName?.replace(/^Microsoft /, '')} bottom={d.osVersion} /></span> },
  { key: 'ip', label: 'IP address', cell: (d) => <span className="font-mono text-xs whitespace-nowrap">{d.ipAddress ?? '—'}</span> },
  { key: 'cpu', label: 'CPU', sort: 'cpu', cell: (d) => (d.status === 'offline' ? <span className="text-muted">—</span> : <Usage value={d.cpuPercent} label="CPU" />) },
  { key: 'memory', label: 'Memory', sort: 'memory', cell: (d) => (d.status === 'offline' ? <span className="text-muted">—</span> : <Usage value={d.memoryPercent} label="Memory" />) },
  { key: 'disk', label: 'Fullest drive', sort: 'disk', cell: (d) => <Usage value={d.maxDiskUsagePercent} label="Fullest drive" /> },
  { key: 'health', label: 'Disk health', cell: (d) => <HealthBadge health={d.diskHealth} /> },
  {
    key: 'lastSeen',
    label: 'Last seen',
    sort: 'lastSeen',
    cell: (d) => (
      <span className="whitespace-nowrap" title={dateTime(d.lastSeenAt)}>
        {ago(d.lastSeenAt)}
      </span>
    ),
  },
];

const STORAGE_KEY = 'labmonitor.computers.hiddenColumns';

function TwoLine({ top, bottom }: { top: string | null | undefined; bottom: string | null | undefined }) {
  return (
    <div className="min-w-0">
      <div className="truncate">{top ?? '—'}</div>
      {bottom && <div className="truncate text-xs text-muted">{bottom}</div>}
    </div>
  );
}

function useHiddenColumns() {
  const [hidden, setHidden] = useState<ColumnKey[]>(() => {
    try {
      return JSON.parse(localStorage.getItem(STORAGE_KEY) ?? '[]') as ColumnKey[];
    } catch {
      return [];
    }
  });
  const toggle = (key: ColumnKey) => {
    const next = hidden.includes(key) ? hidden.filter((k) => k !== key) : [...hidden, key];
    setHidden(next);
    localStorage.setItem(STORAGE_KEY, JSON.stringify(next));
  };
  return { hidden, toggle };
}

export function Devices() {
  const [query, setQuery] = useState<DeviceQuery>(currentQuery);
  const [search, setSearch] = useState(query.search);
  const { hidden, toggle } = useHiddenColumns();

  // Links from elsewhere (overview counts, lab map) change the hash; follow them.
  useEffect(() => {
    const onChange = () => {
      const next = currentQuery();
      setQuery(next);
      setSearch(next.search);
    };
    window.addEventListener('hashchange', onChange);
    return () => window.removeEventListener('hashchange', onChange);
  }, []);

  const update = (patch: Partial<DeviceQuery>) => {
    const next = { ...query, page: 1, ...patch };
    setQuery(next);
    // replaceState: filter changes don't fill the browser history and don't fire hashchange.
    window.history.replaceState(null, '', toHash(next));
  };

  useEffect(() => {
    const term = search.trim();
    if (term === query.search) return;
    const timer = window.setTimeout(() => update({ search: term }), 300);
    return () => window.clearTimeout(timer);
  });

  const list = useApi<DevicePage>(apiPath(query), 30);
  const overview = useApi<Overview>('overview');
  const operatingSystems = useApi<string[]>('devices/operating-systems');
  const labs = overview.data?.locations.map((l) => l.location).filter(Boolean) ?? [];
  const visible = columns.filter((c) => !hidden.includes(c.key));
  const filtered = !!(query.search || query.status || query.location || query.os);
  const total = list.data?.total ?? 0;
  const pages = Math.max(1, Math.ceil(total / PAGE_SIZE));
  const first = total === 0 ? 0 : (query.page - 1) * PAGE_SIZE + 1;
  const last = Math.min(total, query.page * PAGE_SIZE);
  const title = query.location ? (query.location === '-' ? 'Unassigned computers' : query.location) : 'Computers';

  const sortBy = (key: SortKey) => update({ sort: key, dir: query.sort === key && query.dir === 'asc' ? 'desc' : 'asc' });

  return (
    <>
      <PageHeader
        title={title}
        description={list.data ? `${total.toLocaleString()} computer${total === 1 ? '' : 's'}${filtered ? ' match these filters' : ''}.` : 'Every computer running the LabMonitor agent.'}
        actions={<>{query.location && query.location !== '-' && <LabOperationsMenu lab={query.location} />}<RefreshMeta updatedAt={list.updatedAt} onRefresh={list.reload} /></>}
      />
      {overview.data && <section aria-label="Computer status summary" className="mb-4 grid grid-cols-2 gap-4 md:grid-cols-3 2xl:grid-cols-5">{([
        { label: 'Total computers', value: overview.data.total, icon: <Monitor />, status: '', tone: 'blue' },
        { label: 'Online', value: overview.data.online, icon: <Wifi />, status: 'online', tone: 'green' },
        { label: 'Needs attention', value: overview.data.degraded, icon: <AlertTriangle />, status: 'degraded', tone: 'amber' },
        { label: 'Offline', value: overview.data.offline, icon: <CircleOff />, status: 'offline', tone: 'red' },
        { label: 'Blocked', value: overview.data.blocked, icon: <Shield />, status: 'blocked', tone: 'neutral' },
      ] as const).map((item) => <StatCard key={item.label} label={item.label} value={item.value.toLocaleString()} icon={item.icon} tone={item.tone} detail={item.status && overview.data!.total ? `${(item.value / overview.data!.total * 100).toFixed(1)}%` : undefined} onClick={() => update({ status: item.status })} />)}</section>}
      <Panel>
        <div className="flex flex-wrap items-center gap-2 border-b border-line p-3">
          <div className="relative min-w-60 flex-1">
            <Search className="pointer-events-none absolute top-1/2 left-2.5 size-4 -translate-y-1/2 text-muted" aria-hidden="true" />
            <Input type="search" aria-label="Search computers" placeholder="Search name, IP, lab, model or operating system" value={search} onChange={(e) => setSearch(e.target.value)} className="pl-8" />
          </div>
          <Select aria-label="Status" value={query.status} onChange={(e) => update({ status: e.target.value })} className="w-auto">
            <option value="">All statuses</option>
            <option value="online">Online</option>
            <option value="degraded">Needs attention</option>
            <option value="offline">Offline</option>
            <option value="blocked">Blocked</option>
          </Select>
          <Select aria-label="Lab" value={query.location} onChange={(e) => update({ location: e.target.value })} className="w-auto max-w-56">
            <option value="">All labs</option>
            {labs.map((l) => (
              <option key={l} value={l}>
                {l}
              </option>
            ))}
            <option value="-">Unassigned</option>
          </Select>
          <Select aria-label="Operating system" value={query.os} onChange={(e) => update({ os: e.target.value })} className="w-auto max-w-56"><option value="">All operating systems</option>{Array.isArray(operatingSystems.data) && operatingSystems.data.map((name) => <option key={name}>{name}</option>)}</Select>
          {filtered && (
            <Button variant="ghost" onClick={() => { setSearch(''); update({ search: '', status: '', location: '', os: '' }); }}>
              Clear filters
            </Button>
          )}
          <DropdownMenu.Root>
            <DropdownMenu.Trigger asChild>
              <Button className="ml-auto">
                <Columns3 aria-hidden="true" />
                Columns
              </Button>
            </DropdownMenu.Trigger>
            <DropdownMenu.Portal>
              <DropdownMenu.Content align="end" sideOffset={6} className="z-50 min-w-48 rounded-md border border-line bg-surface p-1 shadow-[0_8px_24px_-8px_rgb(16_36_61/0.3)]">
                {columns.map((c) => (
                  <DropdownMenu.CheckboxItem
                    key={c.key}
                    checked={!hidden.includes(c.key)}
                    onCheckedChange={() => toggle(c.key)}
                    onSelect={(e) => e.preventDefault()}
                    className="flex h-8 cursor-pointer items-center gap-2 rounded-sm px-2 text-sm outline-none data-[highlighted]:bg-subtle"
                  >
                    <span className="grid size-4 place-items-center rounded-sm border border-line-strong">
                      <DropdownMenu.ItemIndicator>
                        <svg viewBox="0 0 12 12" className="size-3 text-primary" aria-hidden="true">
                          <path d="M2.5 6.5 5 9l4.5-6" fill="none" stroke="currentColor" strokeWidth="2" />
                        </svg>
                      </DropdownMenu.ItemIndicator>
                    </span>
                    {c.label}
                  </DropdownMenu.CheckboxItem>
                ))}
              </DropdownMenu.Content>
            </DropdownMenu.Portal>
          </DropdownMenu.Root>
        </div>

        <ErrorState message={list.error} onRetry={list.reload} className="m-3" />
        {!list.data ? (
          !list.error && <Loading rows={8} />
        ) : list.data.rows.length === 0 ? (
          <EmptyState title="No computers found" action={filtered && <Button onClick={() => { setSearch(''); update({ search: '', status: '', location: '', os: '' }); }}>Clear filters</Button>}>
            {filtered ? 'No computer matches these filters.' : 'Computers appear here once the agent is installed. Create an enrollment code in Settings to start.'}
          </EmptyState>
        ) : (
          <TableScroll label="Computers" className="max-h-[calc(100dvh-16rem)] overflow-y-auto">
            <table className="data-table" aria-busy={list.loading}>
              <thead>
                <tr>
                  <SortHeader label="Computer" sortKey="hostname" query={query} onSort={sortBy} />
                  {visible.map((c) => (c.sort ? <SortHeader key={c.key} label={c.label} sortKey={c.sort} query={query} onSort={sortBy} /> : <th key={c.key} scope="col">{c.label}</th>))}
                </tr>
              </thead>
              <tbody>
                {list.data.rows.map((d) => (
                  <tr key={d.id} data-href onClick={(e) => { if (!(e.target as HTMLElement).closest('a')) navigate('devices', d.id); }}>
                    <td className="min-w-48">
                      <a href={link('devices', d.id)} className="font-medium text-ink no-underline hover:text-primary-strong hover:underline">
                        {d.hostname}
                      </a>
                      {d.reEnrollmentRequestedAt && !d.reEnrollmentApprovedUntil && (
                        <Badge tone="warning" className="ml-2">
                          Needs approval
                        </Badge>
                      )}
                      <div className="text-xs text-muted">{d.location ?? 'No lab'}</div>
                    </td>
                    {visible.map((c) => (
                      <td key={c.key}>{c.cell(d)}</td>
                    ))}
                  </tr>
                ))}
              </tbody>
            </table>
          </TableScroll>
        )}

        {list.data && total > 0 && (
          <nav aria-label="Pages" className="flex flex-wrap items-center justify-between gap-2 border-t border-line px-3 py-2.5 text-sm text-muted">
            <span className="tabular-nums">
              Showing {first.toLocaleString()}–{last.toLocaleString()} of {total.toLocaleString()}
            </span>
            <div className="flex items-center gap-2">
              <Button size="sm" disabled={query.page <= 1} onClick={() => update({ page: query.page - 1 })}>
                <ChevronLeft aria-hidden="true" />
                Previous
              </Button>
              <span className="tabular-nums">
                Page {query.page} of {pages}
              </span>
              <Button size="sm" disabled={query.page >= pages} onClick={() => update({ page: query.page + 1 })}>
                Next
                <ChevronRight aria-hidden="true" />
              </Button>
            </div>
          </nav>
        )}
      </Panel>
    </>
  );
}

function SortHeader({ label, sortKey, query, onSort }: { label: string; sortKey: SortKey; query: DeviceQuery; onSort: (key: SortKey) => void }) {
  const active = query.sort === sortKey;
  const Icon = query.dir === 'desc' ? ArrowDown : ArrowUp;
  return (
    <th scope="col" aria-sort={active ? (query.dir === 'asc' ? 'ascending' : 'descending') : undefined}>
      <button type="button" onClick={() => onSort(sortKey)} className="-mx-1 inline-flex items-center gap-1 rounded-sm px-1 font-semibold hover:text-ink">
        {label}
        {active ? <Icon className="size-3.5" aria-hidden="true" /> : <span className="size-3.5" aria-hidden="true" />}
      </button>
    </th>
  );
}
