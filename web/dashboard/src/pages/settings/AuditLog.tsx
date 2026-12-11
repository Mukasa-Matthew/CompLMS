import type { AuditEntry } from '../../api';
import { dateTime } from '../../format';
import { useApi } from '../../hooks';
import { Panel, TableScroll } from '../../ui/Panel';
import { EmptyState, ErrorState, Loading } from '../../ui/States';
import { auditLabel } from './labels';

export function AuditLog() {
  const { data, error, reload } = useApi<AuditEntry[]>('audit');
  return (
    <Panel title="Audit log" description="The latest 200 security and administration events, newest first.">
      <ErrorState message={error} onRetry={reload} className="m-4" />
      {!data ? (
        !error && <Loading rows={6} />
      ) : data.length === 0 ? (
        <EmptyState title="Nothing recorded yet" />
      ) : (
        <TableScroll label="Audit log" className="max-h-[36rem] overflow-y-auto">
          <table className="data-table">
            <thead>
              <tr>
                <th scope="col">When</th>
                <th scope="col">Who</th>
                <th scope="col">What</th>
                <th scope="col">Target</th>
                <th scope="col">Details</th>
              </tr>
            </thead>
            <tbody>
              {data.map((a) => (
                <tr key={a.id}>
                  <td className="whitespace-nowrap">{dateTime(a.at)}</td>
                  <td>{a.actor}</td>
                  <td title={a.action}>{auditLabel(a.action)}</td>
                  <td>{a.target ?? '—'}</td>
                  <td className="text-muted">{a.detail ?? '—'}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </TableScroll>
      )}
    </Panel>
  );
}
