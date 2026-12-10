import { useEffect, useState } from 'react';
import type { SoftwareSummary } from '../api';
import { Empty, ErrorAlert, Loading, Panel } from '../components/common';
import { useApi } from '../hooks';
import { link } from '../router';
import { SoftwareHistory } from './SoftwareHistory';

type SoftwareDevice = { id: string; hostname: string; location: string | null; version: string | null };

export function Software() {
  const [search, setSearch] = useState('');
  const [term, setTerm] = useState('');
  const [selected, setSelected] = useState<string>();
  useEffect(() => { const timer = setTimeout(() => setTerm(search.trim()), 250); return () => clearTimeout(timer); }, [search]);
  const { data, error } = useApi<SoftwareSummary[]>(`software${term ? `?search=${encodeURIComponent(term)}` : ''}`);
  return <><div className="page-header"><div><h1>Software inventory</h1><p>Find an application and see exactly which computers have it installed.</p></div></div><ErrorAlert message={error} />
    <Panel><div className="toolbar"><input type="search" placeholder="Search software" value={search} onChange={e => setSearch(e.target.value)} /></div>
      {!data ? <Loading /> : data.length === 0 ? <Empty title="No software found" /> : <div className="table-wrap"><table><thead><tr><th>Application</th><th>Publisher</th><th>Version</th><th>Computers</th><th></th></tr></thead><tbody>{data.map((app, i) => <tr key={`${app.name}-${app.version}-${i}`}><td className="strong">{app.name}</td><td>{app.publisher ?? '—'}</td><td>{app.version ?? '—'}</td><td><span className="badge blue">{app.deviceCount}</span></td><td className="num"><button className="small" onClick={() => setSelected(app.name)}>View computers</button></td></tr>)}</tbody></table></div>}</Panel>
    {selected && <SoftwareComputers name={selected} close={() => setSelected(undefined)} />}
    <SoftwareHistory /></>;
}

function SoftwareComputers({ name, close }: { name: string; close: () => void }) {
  const { data, error } = useApi<SoftwareDevice[]>(`software/devices?name=${encodeURIComponent(name)}`);
  return <Panel className="mt" title={name} actions={<button className="small" onClick={close}>Close</button>}><ErrorAlert message={error} />{!data ? <Loading /> : data.length === 0 ? <Empty title="No computers found" /> : <div className="table-wrap"><table><thead><tr><th>Computer</th><th>Lab or group</th><th>Installed version</th></tr></thead><tbody>{data.map(d => <tr key={d.id}><td><a className="strong" href={link('devices', d.id)}>{d.hostname}</a></td><td>{d.location ?? 'Not assigned'}</td><td>{d.version ?? '—'}</td></tr>)}</tbody></table></div>}</Panel>;
}
