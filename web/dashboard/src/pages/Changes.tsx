import type { ChangeRow, Overview } from '../api';
import { categoryLabel, ChangeFeed, changeCategories } from '../features/ChangeFeed';
import { useApi } from '../hooks';
import { useEffect, useState } from 'react';
import { link } from '../router';
import { ago, dateTime } from '../format';
import { PageHeader } from '../ui/PageHeader';
import { Panel, TableScroll } from '../ui/Panel';
import { RefreshMeta } from '../ui/RefreshMeta';
import { EmptyState, ErrorState, Loading } from '../ui/States';
import { Input, Select } from '../ui/Field';
import { Button } from '../ui/Button';
import { Activity, Box, Cpu, Monitor } from 'lucide-react';
import { StatCard } from '../ui/StatCard';

const LIMIT = 50;

export function Changes() {
  const [category, setCategory] = useState('');
  const [query, setQuery] = useState('');
  const [term, setTerm] = useState('');
  const [page, setPage] = useState(0);
  const [lab, setLab] = useState('');
  const [days, setDays] = useState('');
  const [view, setView] = useState<'table' | 'timeline'>('table');
  useEffect(() => { const timer = window.setTimeout(() => setTerm(query.trim()), 300); return () => window.clearTimeout(timer); }, [query]);
  const params = new URLSearchParams({ limit: String(LIMIT), offset: String(page * LIMIT) });
  if (category) params.set('category', category); if (lab) params.set('location', lab); if (days) params.set('days', days); if (term) params.set('search', term);
  const { data, error, reload, updatedAt } = useApi<{ rows: ChangeRow[]; total: number; byCategory: { category: string; count: number }[] }>(`changes/page?${params}`, 60);
  const overview = useApi<Overview>('overview', 60);
  const labs = overview.data?.locations.map((l) => l.location).filter(Boolean) ?? [];
  const filtered = data?.rows ?? [];
  const pages = Math.max(1, Math.ceil((data?.total ?? 0) / LIMIT));
  const count = (categories: string[]) => (data?.byCategory ?? []).filter((v) => categories.includes(v.category)).reduce((sum, v) => sum + v.count, 0);
  return (
    <>
      <PageHeader title="Changes" description="Hardware, Windows, network and software changes reported by computers, newest first." actions={<RefreshMeta updatedAt={updatedAt} onRefresh={reload} />} />
      {data && <section aria-label="Change summary" className="mb-4 grid grid-cols-2 gap-4 xl:grid-cols-4"><StatCard label="Matching changes" value={data.total} icon={<Activity />} /><StatCard label="Software changes" value={count(['software'])} icon={<Box />} tone="green" /><StatCard label="Hardware changes" value={count(['processor', 'memory', 'storage', 'network', 'computer'])} icon={<Cpu />} tone="amber" /><StatCard label="Windows changes" value={count(['operatingSystem'])} icon={<Monitor />} /></section>}
      <Panel
        title={category ? `${categoryLabel(category)} changes` : 'All changes'}
        description={data ? `${data.total.toLocaleString()} detected changes match these filters.` : undefined}
        actions={
          <div className="flex flex-wrap items-center gap-2">
          <Input type="search" aria-label="Search changes" placeholder="Search computer, lab or change" value={query} onChange={(e) => { setQuery(e.target.value); setPage(0); }} className="w-64" />
          <Select aria-label="Change lab" value={lab} onChange={(e) => { setLab(e.target.value); setPage(0); }} className="w-auto max-w-48"><option value="">All labs</option>{labs.map((name) => <option key={name}>{name}</option>)}</Select>
          <Select aria-label="Change date range" value={days} onChange={(e) => { setDays(e.target.value); setPage(0); }} className="w-auto"><option value="">All dates</option><option value="1">Last 24 hours</option><option value="7">Last 7 days</option><option value="30">Last 30 days</option></Select>
          <Select aria-label="Category" value={category} onChange={(e) => { setCategory(e.target.value); setPage(0); }} className="w-auto">
            <option value="">All categories</option>
            {changeCategories.map((c) => (
              <option key={c} value={c}>
                {categoryLabel(c)}
              </option>
            ))}
          </Select>
          <Button size="sm" variant={view === 'table' ? 'primary' : 'secondary'} aria-pressed={view === 'table'} onClick={() => setView('table')}>Table</Button>
          <Button size="sm" variant={view === 'timeline' ? 'primary' : 'secondary'} aria-pressed={view === 'timeline'} onClick={() => setView('timeline')}>Timeline</Button>
          </div>
        }
      >
        <ErrorState message={error} onRetry={reload} className="m-4" />
        {!data ? !error && <Loading rows={6} /> : filtered.length === 0 ? <EmptyState title="No changes found">Try a different search or category.</EmptyState> : view === 'timeline' ? <ChangeFeed changes={filtered} /> : <TableScroll label="Detected changes"><table className="data-table"><thead><tr><th scope="col">Computer</th><th scope="col">Lab</th><th scope="col">Detected change</th><th scope="col">Category</th><th scope="col">Detected</th></tr></thead><tbody>{filtered.map((c) => <tr key={c.id}><td><a href={link('devices', c.deviceId, 'changes')} className="font-medium">{c.hostname}</a></td><td>{c.location ?? '—'}</td><td>{c.summary}</td><td>{categoryLabel(c.category)}</td><td title={dateTime(c.detectedAt)} className="whitespace-nowrap">{ago(c.detectedAt)}</td></tr>)}</tbody></table></TableScroll>}
        {data && data.total > 0 && <nav aria-label="Change pages" className="flex items-center justify-between gap-2 border-t border-line p-4 text-sm text-muted"><span>Page {page + 1} of {pages} · {data.total.toLocaleString()} changes</span><div className="flex gap-2"><Button size="sm" disabled={page === 0} onClick={() => setPage(page - 1)}>Previous</Button><Button size="sm" disabled={page + 1 >= pages} onClick={() => setPage(page + 1)}>Next</Button></div></nav>}
      </Panel>
    </>
  );
}
