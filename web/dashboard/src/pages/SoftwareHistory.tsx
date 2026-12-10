import { useState } from 'react';
import type { ChangeRow } from '../api';
import { Empty, ErrorAlert, Loading, Panel } from '../components/common';
import { dateTime } from '../format';
import { useApi } from '../hooks';
import { link } from '../router';

const actions: Record<string, string> = { added: 'Installed', removed: 'Uninstalled', changed: 'Version changed' };

export function SoftwareHistory() {
  const [computer, setComputer] = useState('');
  const [application, setApplication] = useState('');
  const [offset, setOffset] = useState(0);
  const query = new URLSearchParams({ computer, application, offset: String(offset) });
  const { data, error, loading } = useApi<{ rows: ChangeRow[]; hasMore: boolean }>(`software/history?${query}`, 60);
  return <Panel title="Software history" className="mt">
    <div className="toolbar">
      <input aria-label="Filter history by computer" type="search" placeholder="Computer name" value={computer}
        onChange={e => { setComputer(e.target.value); setOffset(0); }} />
      <input aria-label="Filter history by application" type="search" placeholder="Application name" value={application}
        onChange={e => { setApplication(e.target.value); setOffset(0); }} />
    </div>
    <ErrorAlert message={error} />
    {loading ? <Loading /> : !error && (data?.rows.length ? <div className="table-wrap"><table>
      <thead><tr>{['Detected at', 'Computer', 'Application', 'Action', 'Previous version', 'New version'].map(label => <th key={label}>{label}</th>)}</tr></thead>
      <tbody>{data.rows.map(row => <tr key={row.id}>
        <td>{dateTime(row.detectedAt)}</td><td><a href={link('devices', row.deviceId)}>{row.hostname}</a></td>
        <td>{row.subject}</td><td>{actions[row.changeType] ?? row.changeType}</td>
        <td>{row.previousValue ?? (row.changeType === 'added' ? '—' : 'Unknown')}</td>
        <td>{row.currentValue ?? (row.changeType === 'removed' ? '—' : 'Unknown')}</td>
      </tr>)}</tbody>
    </table></div> : <Empty title="No matching software changes">Changes appear when an inventory scan detects a difference from the previous scan.</Empty>)}
    {(offset > 0 || data?.hasMore) && <div className="toolbar">
      <button disabled={offset === 0 || loading} onClick={() => setOffset(offset - 50)}>Previous</button>
      <button disabled={!data?.hasMore || loading} onClick={() => setOffset(offset + 50)}>Next</button>
    </div>}
  </Panel>;
}
