import { useState, type FormEvent } from 'react';
import type { ChangeRow, DeviceDetail as Detail, Application, TelemetryPoint } from '../api';
import { api } from '../api';
import { ChangeFeed, Empty, ErrorAlert, Facts, HealthBadge, Loading, Panel, StatusBadge, Usage } from '../components/common';
import { LineChart, Legend, type Series } from '../components/LineChart';
import { ago, bytes, dateTime, duration, reasonLabel } from '../format';
import { useApi } from '../hooks';
import { link, navigate } from '../router';

type SoftwareResponse = { collectedAt: string | null; applications: Application[] };
type TelemetryResponse = { hours: number; points: TelemetryPoint[] };
const tabs = ['summary', 'hardware', 'software', 'performance', 'changes'];

export function DeviceDetail({ id, tab }: { id: string; tab: string }) {
  const selected = tabs.includes(tab) ? tab : 'summary';
  const detail = useApi<Detail>(`devices/${id}`, 30);
  if (!detail.data) return detail.error ? <ErrorAlert message={detail.error} /> : <Loading />;
  const d = detail.data;
  return <><div className="breadcrumb"><a href={link('devices')}>Computers</a> / {d.device.hostname}</div><div className="page-header"><div><div className="device-title"><h1>{d.device.hostname}</h1><StatusBadge status={d.device.status} /></div><p>{d.device.location ?? 'No location'} · Last seen {ago(d.device.lastSeenAt)}</p></div></div><ErrorAlert message={detail.error} />
    <nav className="tabs">{tabs.map(t => <a className={selected === t ? 'active' : ''} href={link('devices', id, t)} key={t}>{t[0]!.toUpperCase() + t.slice(1)}</a>)}</nav>
    {selected === 'summary' && <Summary detail={d} reload={detail.reload} />}
    {selected === 'hardware' && <Hardware detail={d} />}
    {selected === 'software' && <SoftwareTab id={id} />}
    {selected === 'performance' && <Performance id={id} />}
    {selected === 'changes' && <ChangesTab id={id} />}</>;
}

function Summary({ detail, reload }: { detail: Detail; reload: () => void }) {
  const [location, setLocation] = useState(detail.device.location ?? ''); const [notes, setNotes] = useState(detail.notes ?? ''); const [busy, setBusy] = useState(false); const [message, setMessage] = useState('');
  const save = async (e: FormEvent) => { e.preventDefault(); setBusy(true); try { await api.patch(`devices/${detail.device.id}`, { location, notes }); setMessage('Saved.'); reload(); } catch (x) { setMessage(x instanceof Error ? x.message : String(x)); } finally { setBusy(false); } };
  const blocked = detail.device.status === 'blocked';
  const toggle = async () => { setBusy(true); try { await api.post(`devices/${detail.device.id}/${blocked ? 'unblock' : 'block'}`); reload(); } finally { setBusy(false); } };
  const approvedUntil = detail.device.reEnrollmentApprovedUntil && new Date(detail.device.reEnrollmentApprovedUntil) > new Date() ? detail.device.reEnrollmentApprovedUntil : null;
  const approve = async () => { setBusy(true); try { await api.post(`devices/${detail.device.id}/approve-reenrollment`); reload(); } finally { setBusy(false); } };
  const remove = async () => { if (!confirm(`Delete ${detail.device.hostname} and all of its data?`)) return; await api.del(`devices/${detail.device.id}`); navigate('devices'); };
  return <><div className="device-health"><div><span>CPU</span><Usage value={detail.device.cpuPercent} /></div><div><span>Memory</span><Usage value={detail.device.memoryPercent} /></div><div><span>Fullest drive</span><Usage value={detail.device.maxDiskUsagePercent} /></div><div><span>Disk health</span><HealthBadge health={detail.device.diskHealth} /></div></div>
    {detail.device.statusReasons.length > 0 && <div className="alert warning mt"><strong>Needs attention:</strong> {detail.device.statusReasons.map(reasonLabel).join(' · ')}</div>}
    <div className="grid grid-2 mt"><Panel title="Computer identity"><div className="panel-body"><Facts items={[["Manufacturer", detail.device.manufacturer], ["Model", detail.device.model], ["Serial number", detail.device.serialNumber], ["Windows", detail.device.osName], ["Version", detail.device.osVersion], ["IP address", detail.device.ipAddress], ["MAC address", detail.primaryMacAddress], ["Agent version", detail.device.agentVersion], ["Uptime", duration(detail.uptimeSeconds)], ["Enrolled", dateTime(detail.enrolledAt)], ["Last inventory", detail.hardware ? ago(detail.hardware.collectedAt) : 'Never'], ["Installed applications", detail.softwareCount]]} /></div></Panel>
    <Panel title="Organise"><form className="panel-body form-stack" onSubmit={save}><label className="field">Location<input value={location} onChange={e => setLocation(e.target.value)} maxLength={100} /></label><label className="field">Notes<textarea value={notes} onChange={e => setNotes(e.target.value)} maxLength={2000} /></label>{message && <div className="small muted">{message}</div>}<button className="primary" disabled={busy}>Save</button></form></Panel>
    <Panel title="Administration" className="danger-zone"><div className="panel-body">{detail.device.reEnrollmentRequestedAt && <div className="danger-row"><div><strong>Re-registration requested</strong><p>This computer asked for a new key on {dateTime(detail.device.reEnrollmentRequestedAt)}. {approvedUntil ? `Approved until ${dateTime(approvedUntil)}; the computer receives its new key the next time it connects.` : 'Approve only if it was reinstalled or its key was lost. The approval lasts 24 hours.'}</p></div>{!approvedUntil && <button className="primary" disabled={busy} onClick={approve}>Approve</button>}</div>}<div className="danger-row"><div><strong>{blocked ? 'Allow reports' : 'Block reports'}</strong><p>{blocked ? 'Let this computer send data again.' : 'Reject future reports from this computer.'}</p></div><button className={blocked ? '' : 'danger'} disabled={busy} onClick={toggle}>{blocked ? 'Unblock' : 'Block'}</button></div><div className="danger-row"><div><strong>Delete computer</strong><p>Permanently removes its inventory, telemetry, and changes.</p></div><button className="danger solid" onClick={remove}>Delete</button></div></div></Panel></div></>;
}

function Hardware({ detail }: { detail: Detail }) {
  const h = detail.hardware;
  if (!h) return <Panel><Empty title="No hardware inventory">This computer has not sent hardware information yet.</Empty></Panel>;
  const x = h.data; const volumes = x.storage?.volumes ?? []; const disks = x.storage?.physicalDisks ?? []; const adapters = x.network?.adapters ?? []; const modules = x.memory?.modules ?? [];
  return <div className="stack">
    <div className="inventory-meta">Inventory collected {dateTime(h.collectedAt)} · received {ago(h.receivedAt)}</div>
    {h.issues.length > 0 && <div className="alert warning"><strong>Some details could not be collected.</strong> {h.issues.map(i => `${i.component}: ${i.message}`).join(' · ')}</div>}
    <div className="grid grid-3"><Panel title="System"><div className="panel-body"><Facts items={[["Manufacturer", x.computer?.manufacturer], ["Model", x.computer?.model], ["Family", x.computer?.systemFamily], ["Serial number", x.computer?.serialNumber], ["BIOS", x.computer?.biosVersion], ["Architecture", x.computer?.architecture]]} /></div></Panel>
      <Panel title="Processor"><div className="panel-body"><Facts items={[["Name", x.processor?.name], ["Manufacturer", x.processor?.manufacturer], ["Sockets", x.processor?.socketCount], ["Physical cores", x.processor?.physicalCores], ["Logical processors", x.processor?.logicalProcessors], ["Maximum speed", x.processor?.maxClockSpeedMhz ? `${x.processor.maxClockSpeedMhz} MHz` : null]]} /></div></Panel>
      <Panel title="Windows"><div className="panel-body"><Facts items={[["Name", x.operatingSystem?.name], ["Edition", x.operatingSystem?.edition], ["Display version", x.operatingSystem?.displayVersion], ["Version", x.operatingSystem?.version], ["Build", x.operatingSystem?.buildNumber], ["Installed", dateTime(x.operatingSystem?.installDateUtc)], ["Last boot", dateTime(x.operatingSystem?.lastBootUtc)]]} /></div></Panel></div>
    <Panel title={`Memory · ${bytes(x.memory?.totalBytes)}`}><div className="table-wrap"><table><thead><tr><th>Slot</th><th>Capacity</th><th>Type</th><th>Speed</th><th>Manufacturer</th><th>Part number</th></tr></thead><tbody>{modules.length ? modules.map((m, i) => <tr key={i}><td>{m.slot ?? m.bankLabel ?? `Module ${i + 1}`}</td><td>{bytes(m.capacityBytes)}</td><td>{m.memoryType ?? '—'}</td><td>{m.configuredSpeedMhz ?? m.speedMhz ? `${m.configuredSpeedMhz ?? m.speedMhz} MHz` : '—'}</td><td>{m.manufacturer ?? '—'}</td><td className="mono">{m.partNumber ?? '—'}</td></tr>) : <tr><td colSpan={6} className="muted">Module details are unavailable.</td></tr>}</tbody></table></div></Panel>
    <Panel title="Storage volumes"><div className="table-wrap"><table><thead><tr><th>Drive</th><th>Label</th><th>File system</th><th>Capacity</th><th>Free</th><th>Used</th></tr></thead><tbody>{volumes.map((v, i) => <tr key={`${v.name}-${i}`}><td className="strong">{v.name}</td><td>{v.label ?? '—'}</td><td>{v.fileSystem ?? '—'}</td><td>{bytes(v.totalBytes)}</td><td>{bytes(v.freeBytes)}</td><td><Usage value={v.usagePercent} /></td></tr>)}</tbody></table></div></Panel>
    <Panel title="Physical disks"><div className="table-wrap"><table><thead><tr><th>Model</th><th>Serial number</th><th>Capacity</th><th>Media</th><th>Connection</th><th>Health</th></tr></thead><tbody>{disks.map((d, i) => <tr key={i}><td className="strong">{d.model ?? `Disk ${i + 1}`}</td><td className="mono">{d.serialNumber ?? '—'}</td><td>{bytes(d.sizeBytes)}</td><td>{d.mediaType ?? '—'}</td><td>{d.busType ?? '—'}</td><td><HealthBadge health={d.healthStatus} /></td></tr>)}</tbody></table></div></Panel>
    <Panel title="Network adapters"><div className="table-wrap"><table><thead><tr><th>Adapter</th><th>Status</th><th>IP addresses</th><th>MAC address</th><th>Speed</th><th>Gateway</th></tr></thead><tbody>{adapters.map((a, i) => <tr key={`${a.name}-${i}`}><td><div className="strong">{a.name}{a.isPrimary && <span className="badge blue inline-badge">Primary</span>}</div><div className="small muted">{a.description}</div></td><td>{a.status ?? '—'}</td><td className="mono">{a.ipv4Addresses?.map(ip => ip.address).join(', ') || '—'}</td><td className="mono">{a.macAddress ?? '—'}</td><td>{a.speedMbps ? `${a.speedMbps.toLocaleString()} Mbps` : '—'}</td><td className="mono">{a.gateways?.join(', ') || '—'}</td></tr>)}</tbody></table></div></Panel>
  </div>;
}

function SoftwareTab({ id }: { id: string }) { const { data, error } = useApi<SoftwareResponse>(`devices/${id}/software`); return <><ErrorAlert message={error} /><Panel title={data?.collectedAt ? `Collected ${ago(data.collectedAt)}` : 'Installed applications'}>{!data ? <Loading /> : data.applications.length === 0 ? <div className="empty">No applications reported.</div> : <div className="table-wrap"><table><thead><tr><th>Name</th><th>Version</th><th>Publisher</th><th>Scope</th></tr></thead><tbody>{data.applications.map((a, i) => <tr key={`${a.name}-${i}`}><td className="strong">{a.name}</td><td>{a.version ?? '—'}</td><td>{a.publisher ?? '—'}</td><td>{a.scope ?? '—'}</td></tr>)}</tbody></table></div>}</Panel></>; }

function Performance({ id }: { id: string }) { const [hours, setHours] = useState(24); const { data, error } = useApi<TelemetryResponse>(`devices/${id}/telemetry?hours=${hours}`, 30); const series: Series[] = [{ key: 'cpu', label: 'CPU', color: '#2563eb', values: data?.points.map(p => p.cpu) ?? [] }, { key: 'memory', label: 'Memory', color: '#7c3aed', values: data?.points.map(p => p.memory) ?? [] }, { key: 'disk', label: 'Fullest drive', color: '#d97706', values: data?.points.map(p => p.disk) ?? [] }]; return <><ErrorAlert message={error} /><Panel title="Performance" actions={<select value={hours} onChange={e => setHours(Number(e.target.value))}><option value={24}>24 hours</option><option value={168}>7 days</option><option value={720}>30 days</option></select>}><div className="panel-body">{!data ? <Loading /> : data.points.length === 0 ? <div className="empty">No telemetry in this period.</div> : <><Legend series={series} /><LineChart times={data.points.map(p => new Date(p.timestamp).getTime())} series={series} /></>}</div></Panel></>; }
function ChangesTab({ id }: { id: string }) { const { data, error } = useApi<ChangeRow[]>(`devices/${id}/changes`); return <><ErrorAlert message={error} /><Panel>{!data ? <Loading /> : <ChangeFeed changes={data} showDevice={false} />}</Panel></>; }
