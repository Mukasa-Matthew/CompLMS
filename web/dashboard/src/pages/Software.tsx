import { Search } from 'lucide-react';
import { useEffect, useState } from 'react';
import type { SoftwareSummary } from '../api';
import { useApi } from '../hooks';
import { link } from '../router';
import { Button } from '../ui/Button';
import { Dialog } from '../ui/Dialog';
import { Input } from '../ui/Field';
import { PageHeader } from '../ui/PageHeader';
import { Panel, TableScroll } from '../ui/Panel';
import { EmptyState, ErrorState, Loading } from '../ui/States';
import { SoftwareHistory } from './SoftwareHistory';

type SoftwareDevice = { id: string; hostname: string; location: string | null; version: string | null };

export function Software() {
  const [search, setSearch] = useState('');
  const [term, setTerm] = useState('');
  const [selected, setSelected] = useState<string>();
  useEffect(() => {
    const timer = window.setTimeout(() => setTerm(search.trim()), 250);
    return () => window.clearTimeout(timer);
  }, [search]);
  const { data, error, reload } = useApi<SoftwareSummary[]>(`software${term ? `?search=${encodeURIComponent(term)}` : ''}`);

  return (
    <>
      <PageHeader title="Software" description="Find an application and see which computers have it installed." />
      <div className="grid gap-5">
        <Panel
          title="Installed applications"
          actions={
            <div className="relative w-72">
              <Search className="pointer-events-none absolute top-1/2 left-2.5 size-4 -translate-y-1/2 text-muted" aria-hidden="true" />
              <Input type="search" aria-label="Search software" placeholder="Search by application name" value={search} onChange={(e) => setSearch(e.target.value)} className="pl-8" />
            </div>
          }
        >
          <ErrorState message={error} onRetry={reload} className="m-4" />
          {!data ? (
            !error && <Loading rows={6} />
          ) : data.length === 0 ? (
            <EmptyState title={term ? 'No applications match' : 'No software reported yet'}>{term ? 'Try a shorter or different name.' : 'Applications appear after computers send their first inventory.'}</EmptyState>
          ) : (
            <TableScroll label="Installed applications" className="max-h-[32rem] overflow-y-auto">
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
                  {data.map((app, i) => (
                    <tr key={`${app.name}-${app.version}-${i}`}>
                      <td className="font-medium">{app.name}</td>
                      <td>{app.publisher ?? '—'}</td>
                      <td>{app.version ?? '—'}</td>
                      <td className="text-right tabular-nums">{app.deviceCount.toLocaleString()}</td>
                      <td className="text-right">
                        <Button size="sm" onClick={() => setSelected(app.name)}>
                          Show computers
                        </Button>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </TableScroll>
          )}
        </Panel>
        <SoftwareHistory />
      </div>
      {selected && <SoftwareComputers name={selected} onClose={() => setSelected(undefined)} />}
    </>
  );
}

function SoftwareComputers({ name, onClose }: { name: string; onClose: () => void }) {
  const { data, error, reload } = useApi<SoftwareDevice[]>(`software/devices?name=${encodeURIComponent(name)}`);
  return (
    <Dialog open onOpenChange={(open) => !open && onClose()} title={name} description={data ? `Installed on ${data.length.toLocaleString()} computer${data.length === 1 ? '' : 's'}.` : undefined} className="w-[min(40rem,calc(100vw-2rem))]">
      <ErrorState message={error} onRetry={reload} />
      {!data ? (
        !error && <Loading />
      ) : data.length === 0 ? (
        <EmptyState title="No computers found" />
      ) : (
        <TableScroll label={`Computers with ${name}`} className="max-h-[55vh] overflow-y-auto rounded-md border border-line">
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
                <tr key={d.id}>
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
        </TableScroll>
      )}
    </Dialog>
  );
}
