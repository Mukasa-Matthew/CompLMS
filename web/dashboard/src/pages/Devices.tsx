import { useEffect, useMemo, useState } from 'react';
import type { DeviceRow, Overview } from '../api';
import { Empty, ErrorAlert, HealthBadge, Loading, Panel, StatusBadge, Usage } from '../components/common';
import { ago, dateTime } from '../format';
import { useApi } from '../hooks';
import { navigate } from '../router';

/** Filters live in the hash query ("#/devices?status=offline") so overview cards can link to them. */
function readFilters() {
  const query = new URLSearchParams(window.location.hash.split('?')[1] ?? '');
  return { status: query.get('status') ?? '', location: query.get('location') ?? '' };
}

export function Devices() {
  const initial = readFilters();
  const [search, setSearch] = useState('');
  const [debounced, setDebounced] = useState('');
  const [status, setStatus] = useState(initial.status);
  const [location, setLocation] = useState(initial.location);

  useEffect(() => {
    const timer = window.setTimeout(() => setDebounced(search.trim()), 250);
    return () => window.clearTimeout(timer);
  }, [search]);

  useEffect(() => {
    const onChange = () => {
      const f = readFilters();
      setStatus(f.status);
      setLocation(f.location);
    };
    window.addEventListener('hashchange', onChange);
    return () => window.removeEventListener('hashchange', onChange);
  }, []);

  const path = useMemo(() => {
    const query = new URLSearchParams();
    if (debounced) query.set('search', debounced);
    if (status) query.set('status', status);
    if (location) query.set('location', location);
    const qs = query.toString();
    return qs ? `devices?${qs}` : 'devices';
  }, [debounced, status, location]);

  const { data, error } = useApi<DeviceRow[]>(path, 30);
  const overview = useApi<Overview>('overview');
  const locations = overview.data?.locations.map((l) => l.location).filter(Boolean) ?? [];
  const chooseGroup = (value: string) => {
    setLocation(value);
    const query = new URLSearchParams(window.location.hash.split('?')[1] ?? '');
    if (value) query.set('location', value);
    else query.delete('location');
    window.location.hash = `#/devices${query.size ? `?${query}` : ''}`;
  };

  return (
    <>
      <div className="page-header">
        <div>
          <h1>{location ? (location === '-' ? 'Unassigned computers' : location) : 'All computers'}</h1>
          <p>{data ? `${data.length} computer${data.length === 1 ? '' : 's'} shown` : 'Browse the entire estate or select a lab/group.'}</p>
        </div>
      </div>
      <ErrorAlert message={error} />
      {overview.data && <div className="group-cards" aria-label="Computer groups">
        <button className={!location ? 'active' : ''} onClick={() => chooseGroup('')}><span>All computers</span><strong>{overview.data.total}</strong><small>{overview.data.online} online</small></button>
        {overview.data.locations.map(group => {
          const value = group.location || '-'; const label = group.location || 'Unassigned';
          return <button key={value} className={location === value ? 'active' : ''} onClick={() => chooseGroup(value)}><span>{label}</span><strong>{group.total}</strong><small>{group.online} online</small></button>;
        })}
      </div>}
      <Panel>
        <div className="toolbar">
          <input
            type="search"
            placeholder="Search by name, serial number, model, IP address or location"
            value={search}
            onChange={(e) => setSearch(e.target.value)}
          />
          <select value={status} onChange={(e) => setStatus(e.target.value)} aria-label="Status">
            <option value="">All statuses</option>
            <option value="online">Online</option>
            <option value="degraded">Needs attention</option>
            <option value="offline">Offline</option>
            <option value="blocked">Blocked</option>
          </select>
          <select value={location} onChange={(e) => chooseGroup(e.target.value)} aria-label="Lab or group">
            <option value="">All labs/groups</option>
            {locations.map((l) => (
              <option key={l} value={l}>
                {l}
              </option>
            ))}
            <option value="-">Unassigned</option>
          </select>
          {(debounced || status || location) && <button onClick={() => { setSearch(''); setDebounced(''); setStatus(''); chooseGroup(''); }}>Clear filters</button>}
        </div>
        {!data ? (
          <Loading />
        ) : data.length === 0 ? (
          <Empty title="No computers found">{debounced || status || location ? 'Try clearing the filters.' : 'Computers appear here once the agent is installed.'}</Empty>
        ) : (
          <div className="table-wrap">
            <table>
              <thead>
                <tr>
                  <th>Computer</th>
                  <th>Status</th>
                  <th>Model</th>
                  <th>Windows</th>
                  <th>IP address</th>
                  <th>CPU</th>
                  <th>Memory</th>
                  <th>Fullest drive</th>
                  <th>Disk health</th>
                  <th>Last seen</th>
                </tr>
              </thead>
              <tbody>
                {data.map((d) => (
                  <tr key={d.id} className="clickable" onClick={() => navigate('devices', d.id)}>
                    <td>
                      <div className="strong">
                        {d.hostname}
                        {d.reEnrollmentRequestedAt && <span className="badge amber inline-badge">Needs approval</span>}
                      </div>
                      <div className="small muted">{d.location ?? 'No location'}</div>
                    </td>
                    <td>
                      <StatusBadge status={d.status} />
                    </td>
                    <td>
                      <div>{d.model ?? '—'}</div>
                      <div className="small muted">{d.manufacturer}</div>
                    </td>
                    <td>
                      <div>{d.osName?.replace(/^Microsoft /, '') ?? '—'}</div>
                      <div className="small muted">{d.osVersion}</div>
                    </td>
                    <td className="mono nowrap">{d.ipAddress ?? '—'}</td>
                    <td>{d.status === 'offline' ? <span className="faint">—</span> : <Usage value={d.cpuPercent} />}</td>
                    <td>{d.status === 'offline' ? <span className="faint">—</span> : <Usage value={d.memoryPercent} />}</td>
                    <td>
                      <Usage value={d.maxDiskUsagePercent} />
                    </td>
                    <td>
                      <HealthBadge health={d.diskHealth} />
                    </td>
                    <td className="nowrap" title={dateTime(d.lastSeenAt)}>
                      {ago(d.lastSeenAt)}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </Panel>
    </>
  );
}
