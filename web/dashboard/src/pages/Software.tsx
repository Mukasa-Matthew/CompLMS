import { AppWindow, Building2, Monitor, Search } from 'lucide-react';
import { useEffect, useState } from 'react';
import type { Overview, SoftwareSummary } from '../api';
import { useApi } from '../hooks';
import { link } from '../router';
import { Button } from '../ui/Button';
import { Dialog } from '../ui/Dialog';
import { Input, Select } from '../ui/Field';
import { PageHeader } from '../ui/PageHeader';
import { Panel, TableScroll } from '../ui/Panel';
import { EmptyState, ErrorState, Loading } from '../ui/States';
import { StatCard } from '../ui/StatCard';
import { SoftwareIcon } from '../ui/InventoryIcons';
import { SoftwareHistory } from './SoftwareHistory';

type SoftwareDevice = { id: string; hostname: string; location: string | null; version: string | null };

export function Software() {
  const [search, setSearch] = useState(() => new URLSearchParams(window.location.hash.split('?')[1] ?? '').get('search') ?? '');
  const [term, setTerm] = useState('');
  const [selected, setSelected] = useState<{ name: string; publisher: string | null }>();
  const [publisher, setPublisher] = useState('');
  const [sort, setSort] = useState<'name' | 'publisher' | 'version' | 'deviceCount'>('name');
  const [page, setPage] = useState(0);
  useEffect(() => {
    const onHashChange = () => setSearch(new URLSearchParams(window.location.hash.split('?')[1] ?? '').get('search') ?? '');
    window.addEventListener('hashchange', onHashChange);
    return () => window.removeEventListener('hashchange', onHashChange);
  }, []);
  useEffect(() => {
    const timer = window.setTimeout(() => setTerm(search.trim()), 250);
    return () => window.clearTimeout(timer);
  }, [search]);
  const { data, error, reload } = useApi<SoftwareSummary[]>(`software${term ? `?search=${encodeURIComponent(term)}` : ''}`);
  const overview = useApi<Overview>('overview', 30);
  const publishers = [...new Set((data ?? []).map((a) => a.publisher).filter((p): p is string => !!p))].sort();
  const apps = (data ?? []).filter((a) => !publisher || a.publisher === publisher).slice().sort((a, b) => sort === 'deviceCount' ? b.deviceCount - a.deviceCount : (a[sort] ?? '').localeCompare(b[sort] ?? '', undefined, { numeric: true }));
  const pages = Math.max(1, Math.ceil(apps.length / 25));
  const currentPage = Math.min(page, pages - 1);

  return (
    <>
      <PageHeader title="Software" description="Find an application and see which computers have it installed." />
      <div className="mb-4 flex flex-wrap gap-2">
        <a href={link('software', 'catalog')} className="inline-flex h-9 items-center gap-2 rounded-md border border-line-strong bg-surface px-3.5 text-sm font-medium text-ink transition-colors hover:bg-subtle">Open installer catalog</a>
        <a href={link('software', 'packages')} className="inline-flex h-9 items-center gap-2 rounded-md border border-line-strong bg-surface px-3.5 text-sm font-medium text-ink transition-colors hover:bg-subtle">Packages</a>
      </div>
      {data && <section aria-label="Software summary" className="mb-4 grid grid-cols-1 gap-4 sm:grid-cols-3"><StatCard label="Application names in loaded results" value={new Set(data.map((a) => a.name)).size} icon={<AppWindow />} /><StatCard label="Publishers in loaded results" value={new Set(data.map((a) => a.publisher).filter(Boolean)).size} icon={<Building2 />} /><StatCard label="Monitored computers" value={overview.data?.total ?? '—'} icon={<Monitor />} /></section>}
      <div className="grid gap-5">
        <Panel
          title="Installed applications"
          description="Showing up to 1,000 matching application/version entries."
          actions={
            <div className="flex flex-wrap gap-2"><div className="relative w-72">
              <Search className="pointer-events-none absolute top-1/2 left-2.5 size-4 -translate-y-1/2 text-muted" aria-hidden="true" />
              <Input type="search" aria-label="Search software" placeholder="Search name, publisher or version" value={search} onChange={(e) => { setSearch(e.target.value); setPage(0); }} className="pl-8" />
            </div><Select aria-label="Software publisher" value={publisher} onChange={(e) => { setPublisher(e.target.value); setPage(0); }} className="w-auto max-w-48"><option value="">All publishers</option>{publishers.map((p) => <option key={p}>{p}</option>)}</Select><Select aria-label="Sort software" value={sort} onChange={(e) => setSort(e.target.value as typeof sort)} className="w-auto"><option value="name">Sort by name</option><option value="publisher">Sort by publisher</option><option value="version">Sort by version</option><option value="deviceCount">Most computers</option></Select></div>
          }
        >
          <ErrorState message={error} onRetry={reload} className="m-4" />
          {!data ? (
            !error && <Loading rows={6} />
          ) : data.length === 0 ? (
            <EmptyState title={term ? 'No applications match' : 'No software reported yet'}>{term ? 'Try a shorter or different name.' : 'Applications appear after computers send their first inventory.'}</EmptyState>
          ) : apps.length === 0 ? <EmptyState title="No applications match">Try a different publisher or search.</EmptyState> : (
            <><TableScroll label="Installed applications" className="max-h-[32rem] overflow-y-auto">
              <table className="data-table">
                <thead>
                  <tr>
                    <th scope="col">Application</th>
                    <th scope="col">Publisher</th>
                    <th scope="col">Version</th>
                    <th scope="col" className="text-right">
                      Computers
                    </th>
                    <th scope="col">
                      <span className="sr-only">Actions</span>
                    </th>
                  </tr>
                </thead>
                <tbody>
                  {apps.slice(currentPage * 25, (currentPage + 1) * 25).map((app, i) => (
                    <tr key={`${app.name}-${app.version}-${i}`}>
                      <td className="font-medium"><span className="flex items-center gap-2"><SoftwareIcon name={app.name} publisher={app.publisher} />{app.name}</span></td>
                      <td>{app.publisher ?? '—'}</td>
                      <td>{app.version ?? '—'}</td>
                      <td className="text-right tabular-nums">{app.deviceCount.toLocaleString()}</td>
                      <td className="text-right">
                        <Button size="sm" onClick={() => setSelected({ name: app.name, publisher: app.publisher })}>
                          Show computers
                        </Button>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </TableScroll><nav aria-label="Software pages" className="flex items-center justify-between gap-2 border-t border-line p-4 text-sm text-muted"><span>{apps.length} loaded entries · Page {currentPage + 1} of {pages}</span><div className="flex gap-2"><Button size="sm" disabled={currentPage === 0} onClick={() => setPage(currentPage - 1)}>Previous</Button><Button size="sm" disabled={currentPage + 1 >= pages} onClick={() => setPage(currentPage + 1)}>Next</Button></div></nav></>
          )}
        </Panel>
        <SoftwareHistory />
      </div>
      {selected && <SoftwareComputers name={selected.name} publisher={selected.publisher} onClose={() => setSelected(undefined)} />}
    </>
  );
}

function SoftwareComputers({ name, publisher, onClose }: { name: string; publisher: string | null; onClose: () => void }) {
  const { data, error, reload } = useApi<SoftwareDevice[]>(`software/devices?name=${encodeURIComponent(name)}`);
  const versions = new Map<string, number>();
  for (const row of data ?? []) { const version = row.version || 'Unknown'; versions.set(version, (versions.get(version) ?? 0) + 1); }
  const computerCount = new Set((data ?? []).map((row) => row.id)).size;
  return (
    <Dialog open onOpenChange={(open) => !open && onClose()} title={name} description={data ? `Installed on ${computerCount.toLocaleString()} computer${computerCount === 1 ? '' : 's'}.` : undefined} className="w-[min(40rem,calc(100vw-2rem))]">
      <SoftwareIcon name={name} publisher={publisher} size={44} />
      <ErrorState message={error} onRetry={reload} />
      {!data ? (
        !error && <Loading />
      ) : data.length === 0 ? (
        <EmptyState title="No computers found" />
      ) : (
        <><div className="mb-3 flex flex-wrap gap-2" aria-label="Detected versions">{[...versions].map(([version, count]) => <span key={version} className="rounded-md bg-primary-soft px-2 py-1 text-xs text-primary">{version} · {count} computer{count === 1 ? '' : 's'}</span>)}</div><TableScroll label={`Computers with ${name}`} className="max-h-[55vh] overflow-y-auto rounded-md border border-line">
          <table className="data-table">
            <thead>
              <tr>
                <th scope="col">Computer</th>
                <th scope="col">Lab</th>
                <th scope="col">Installed version</th>
              </tr>
            </thead>
            <tbody>
              {data.map((d) => (
                <tr key={`${d.id}-${d.version ?? ''}`}>
                  <td>
                    <a href={link('devices', d.id)} className="font-medium">
                      {d.hostname}
                    </a>
                  </td>
                  <td>{d.location ?? 'No lab'}</td>
                  <td>{d.version ?? '—'}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </TableScroll></>
      )}
    </Dialog>
  );
}
