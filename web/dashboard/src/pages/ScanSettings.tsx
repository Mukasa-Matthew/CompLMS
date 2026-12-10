import { useState } from 'react';
import { api } from '../api';
import { Empty, ErrorAlert, Panel } from '../components/common';
import { useApi } from '../hooks';
import { dateTime } from '../format';

type Row = { id: string; hostname: string; location: string | null; minutes: number | null; reportedScanSeconds: number | null; lastHeartbeatAt: string | null };

export function ScanSettings() {
  const { data, reload, error } = useApi<Row[]>('scan-settings', 30);
  const [group, setGroup] = useState('');
  const [minutes, setMinutes] = useState(15);
  const [failure, setFailure] = useState<string>();
  const groups = [...new Set(data?.map(row => row.location).filter((g): g is string => !!g))].sort();
  const selected = group || groups[0] || '';
  const rows = data?.filter(row => row.location === selected);
  const save = async () => {
    try { await api.post('scan-settings', { location: selected, minutes }); setFailure(undefined); reload(); }
    catch (e) { setFailure(e instanceof Error ? e.message : String(e)); }
  };
  return <Panel title="Software scan interval" className="mt">
    <ErrorAlert message={failure ?? error} />
    {groups.length > 0 ? <>
      <div className="toolbar">
        <label>Group <select value={selected} onChange={e => setGroup(e.target.value)}>{groups.map(g => <option key={g}>{g}</option>)}</select></label>
        <label>New interval <select value={minutes} onChange={e => setMinutes(Number(e.target.value))}>
          <option value={0}>Use local configuration</option>
          {[15, 30, 60, 360].map(m => <option key={m} value={m}>{m} minutes</option>)}
        </select></label><button onClick={save}>Save for group</button>
      </div>
      <div className="table-wrap"><table><thead><tr><th>Computer</th><th>Group interval</th><th>Reported interval</th><th>Status</th><th>Last heartbeat</th></tr></thead>
        <tbody>{rows?.map(d => <tr key={d.id}><td>{d.hostname}</td><td>{d.minutes ? d.minutes + ' min' : 'Local configuration'}</td>
          <td>{d.reportedScanSeconds ? d.reportedScanSeconds / 60 + ' min' : '—'}</td>
          <td>{!d.lastHeartbeatAt ? 'Awaiting heartbeat' : !d.reportedScanSeconds ? 'Upgrade required' : !d.minutes ? 'Local configuration' : d.minutes * 60 === d.reportedScanSeconds ? 'Applied' : 'Pending'}</td>
          <td>{dateTime(d.lastHeartbeatAt)}</td></tr>)}</tbody></table></div>
    </> : data && <Empty title="No computers assigned to a group" />}
  </Panel>;
}
