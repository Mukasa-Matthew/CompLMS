import { ChevronLeft, ChevronRight } from 'lucide-react';
import { useEffect, useState } from 'react';
import type { ChangeRow } from '../api';
import { dateTime } from '../format';
import { useApi } from '../hooks';
import { link } from '../router';
import { Badge, type Tone } from '../ui/Badge';
import { Button } from '../ui/Button';
import { Input } from '../ui/Field';
import { Panel, TableScroll } from '../ui/Panel';
import { EmptyState, ErrorState, Loading } from '../ui/States';

const PAGE = 50;
const actions: Record<string, [string, Tone]> = { added: ['Installed', 'success'], removed: ['Uninstalled', 'danger'], changed: ['Version changed', 'info'] };

export function SoftwareHistory() {
  const [computer, setComputer] = useState('');
  const [application, setApplication] = useState('');
  const [filters, setFilters] = useState({ computer: '', application: '' });
  const [offset, setOffset] = useState(0);

  useEffect(() => {
    const timer = window.setTimeout(() => {
      setFilters({ computer: computer.trim(), application: application.trim() });
      setOffset(0);
    }, 300);
    return () => window.clearTimeout(timer);
  }, [computer, application]);

  const query = new URLSearchParams({ ...filters, offset: String(offset) });
  const { data, error, loading, reload } = useApi<{ rows: ChangeRow[]; hasMore: boolean }>(`software/history?${query}`, 60);

  return (
    <Panel
      title="Software history"
      description="Installs, uninstalls and version changes found by inventory scans."
      actions={
        <>
          <Input type="search" aria-label="Filter history by computer" placeholder="Computer name" value={computer} onChange={(e) => setComputer(e.target.value)} className="w-44" />
          <Input type="search" aria-label="Filter history by application" placeholder="Application name" value={application} onChange={(e) => setApplication(e.target.value)} className="w-44" />
        </>
      }
    >
      <ErrorState message={error} onRetry={reload} className="m-4" />
      {loading && !data ? (
        <Loading rows={5} />
      ) : !data ? null : data.rows.length === 0 ? (
        <EmptyState title="No matching software changes">Changes appear when an inventory scan finds a difference from the previous scan.</EmptyState>
      ) : (
        <TableScroll label="Software history">
          <table className="data-table" aria-busy={loading}>
            <thead>
              <tr>
                {['Detected', 'Computer', 'Application', 'Change', 'Previous version', 'New version'].map((label) => (
                  <th key={label} scope="col">
                    {label}
                  </th>
                ))}
              </tr>
            </thead>
            <tbody>
              {data.rows.map((row) => {
                const [label, tone] = actions[row.changeType] ?? [row.changeType, 'neutral' as Tone];
                return (
                  <tr key={row.id}>
                    <td className="whitespace-nowrap">{dateTime(row.detectedAt)}</td>
                    <td>
                      <a href={link('devices', row.deviceId)}>{row.hostname}</a>
                    </td>
                    <td className="font-medium">{row.subject}</td>
                    <td>
                      <Badge tone={tone}>{label}</Badge>
                    </td>
                    <td>{row.previousValue ?? (row.changeType === 'added' ? '—' : 'Unknown')}</td>
                    <td>{row.currentValue ?? (row.changeType === 'removed' ? '—' : 'Unknown')}</td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </TableScroll>
      )}
      {data && (offset > 0 || data.hasMore) && (
        <nav aria-label="Software history pages" className="flex items-center justify-end gap-2 border-t border-line px-3 py-2.5">
          <Button size="sm" disabled={offset === 0 || loading} onClick={() => setOffset(Math.max(0, offset - PAGE))}>
            <ChevronLeft aria-hidden="true" />
            Newer
          </Button>
          <Button size="sm" disabled={!data.hasMore || loading} onClick={() => setOffset(offset + PAGE)}>
            Older
            <ChevronRight aria-hidden="true" />
          </Button>
        </nav>
      )}
    </Panel>
  );
}
