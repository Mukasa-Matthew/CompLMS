import { useEffect, useState } from 'react';
import { LineChart } from '../components/LineChart';
import { useApi } from '../hooks';
import { ago, dateTime } from '../format';
import { Panel } from '../ui/Panel';
import { EmptyState, ErrorState, Loading } from '../ui/States';

type Snapshot = { timestamp: string; total: number; online: number; percentage: number | null };

/** Insert a gap rather than drawing through periods when the server recorded no snapshot. */
export function chartPoints(snapshots: Snapshot[]) {
  const points: { time: number; value: number | null }[] = [];
  for (const snapshot of snapshots) {
    const time = Date.parse(snapshot.timestamp);
    const previous = points.at(-1);
    if (previous && time - previous.time > 7.5 * 60_000) points.push({ time: previous.time + 5 * 60_000, value: null });
    points.push({ time, value: snapshot.percentage });
  }
  return points;
}

export function AvailabilityTrends({ refreshVersion = 0 }: { refreshVersion?: number }) {
  const [range, setRange] = useState('1h');
  return <AvailabilityTrendsRange key={range} range={range} setRange={setRange} refreshVersion={refreshVersion} />;
}

function AvailabilityTrendsRange({ range, setRange, refreshVersion }: { range: string; setRange: (range: string) => void; refreshVersion: number }) {
  const history = useApi<Snapshot[]>(`overview/availability?range=${range}`, 30);
  const reload = history.reload;
  useEffect(() => { if (refreshVersion > 0) reload(); }, [refreshVersion, reload]);
  const points = chartPoints(history.data ?? []);
  const latest = history.data?.at(-1);
  const now = history.updatedAt?.getTime() ?? 0;
  const hours = range === '1h' ? 1 : range === '7d' ? 168 : range === '30d' ? 720 : 24;
  const plotted = [{ time: now - hours * 3_600_000, value: null }, ...points, { time: now, value: null }];
  return <Panel className="h-full" title="System trends" description="Healthy online computers as a percentage of the fleet." actions={<label className="text-xs text-muted"><span className="sr-only">Time range</span><select className="control !w-auto" value={range} onChange={(e) => setRange(e.target.value)}><option value="1h">Last hour</option><option value="24h">Last 24 hours</option><option value="7d">Last 7 days</option><option value="30d">Last 30 days</option></select></label>}>
    <div className="p-4"><ErrorState message={history.error} onRetry={history.reload} />{!history.data ? !history.error && <Loading /> : points.length === 0 ? <EmptyState title="Collecting availability history">Snapshots are recorded every five minutes. Historical data before collection began is unavailable.</EmptyState> : <><div className="mb-3 flex flex-wrap items-end justify-between gap-2"><div><p className="text-xs font-medium text-muted">Last recorded</p><p className="mt-1 text-2xl font-semibold tracking-tight text-ink tabular-nums">{latest?.percentage == null ? '—' : `${latest.percentage.toFixed(1)}%`}</p></div>{latest && <div className="text-right text-xs text-muted"><p>{latest.online} of {latest.total} computers healthy and online</p><p title={dateTime(latest.timestamp)}>{ago(latest.timestamp)}</p></div>}</div><div className="mx-auto max-w-[42rem]"><LineChart times={plotted.map((p) => p.time)} series={[{ key: 'availability', label: 'Healthy online', color: 'var(--color-primary)', values: plotted.map((p) => p.value) }]} width={450} height={230} label="Fleet availability chart" maxGapMs={7.5 * 60_000} /></div><p className="mt-2 text-xs leading-relaxed text-muted">Each point is a five-minute snapshot. Gaps mean no data; an empty fleet has no percentage.</p></>}</div>
  </Panel>;
}
