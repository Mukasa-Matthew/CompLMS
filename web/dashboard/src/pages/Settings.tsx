import { useState, type FormEvent } from 'react';
import type { AdminUser, AuditEntry, EnrollmentCode } from '../api';
import { api } from '../api';
import { ErrorAlert, Loading, Panel } from '../components/common';
import { ago, dateTime } from '../format';
import { useApi } from '../hooks';
import { ChangePassword } from './ChangePassword';
import { ScanSettings } from './ScanSettings';

export function Settings({ username }: { username: string; tab?: string }) {
  const codes = useApi<EnrollmentCode[]>('enrollment-codes'); const users = useApi<AdminUser[]>('users'); const audit = useApi<AuditEntry[]>('audit');
  const [label, setLabel] = useState(''); const [expiresInDays, setExpiresInDays] = useState(7); const [maxUses, setMaxUses] = useState(''); const [newCode, setNewCode] = useState(''); const [error, setError] = useState<string>();
  const createCode = async (e: FormEvent) => { e.preventDefault(); try { const r = await api.post<{ code: string }>('enrollment-codes', { label, expiresInDays, maxUses: maxUses ? Number(maxUses) : null }); setNewCode(r.code); setLabel(''); setMaxUses(''); codes.reload(); } catch (x) { setError(x instanceof Error ? x.message : String(x)); } };
  const revoke = async (id: string) => { await api.post(`enrollment-codes/${id}/revoke`); codes.reload(); };
  return <><div className="page-header"><div><h1>Settings</h1><p>Enrollment, administrator accounts and security activity.</p></div></div><ErrorAlert message={error ?? codes.error ?? users.error ?? audit.error} />
    <Panel title="Enrollment codes"><div className="panel-body form-stack"><p className="muted">Create one code for each lab or computer group. PCs enrolled with the code are automatically assigned to that group.</p>{newCode && <div className="secret-box"><strong>Copy this code now—it is shown only once.</strong><div className="code">{newCode}</div><button onClick={() => navigator.clipboard.writeText(newCode)}>Copy</button></div>}<form className="form-row" onSubmit={createCode}><label className="field">Lab or group name<input value={label} onChange={e => setLabel(e.target.value)} placeholder="Computer Lab 1" required /></label><label className="field">Valid for<select value={expiresInDays} onChange={e => setExpiresInDays(Number(e.target.value))}><option value={7}>7 days</option><option value={30}>30 days</option><option value={365}>1 year</option></select></label><label className="field">Number of computers<input type="number" min={1} max={10000} value={maxUses} onChange={e => setMaxUses(e.target.value)} placeholder="No limit" /></label><button className="primary">Create code</button></form></div>{!codes.data ? <Loading /> : <div className="table-wrap"><table><thead><tr><th>Lab or group</th><th>Code</th><th>Created</th><th>Computers enrolled</th><th>Status</th><th></th></tr></thead><tbody>{codes.data.map(c => <tr key={c.id}><td>{c.label}</td><td className="mono">…{c.hint}</td><td>{dateTime(c.createdAt)}</td><td>{c.useCount} / {c.maxUses ?? '∞'}</td><td>{c.active ? 'Active' : 'Inactive'}</td><td>{c.active && <button className="small danger" onClick={() => revoke(c.id)}>Revoke</button>}</td></tr>)}</tbody></table></div>}</Panel>
    <Panel title="Administrators" className="mt">{!users.data ? <Loading /> : <div className="table-wrap"><table><thead><tr><th>Username</th><th>Created</th><th>Last sign-in</th></tr></thead><tbody>{users.data.map(u => <tr key={u.id}><td className="strong">{u.username}{u.username === username ? ' (you)' : ''}</td><td>{dateTime(u.createdAt)}</td><td>{u.lastLoginAt ? ago(u.lastLoginAt) : 'Never'}</td></tr>)}</tbody></table></div>}</Panel>
    <ChangePassword username={username} />
    <ScanSettings />
    <Panel title="Audit log" className="mt">{!audit.data ? <Loading /> : <div className="table-wrap"><table><thead><tr><th>When</th><th>Administrator</th><th>Action</th><th>Target</th></tr></thead><tbody>{audit.data.map(a => <tr key={a.id}><td>{dateTime(a.at)}</td><td>{a.actor}</td><td>{a.action}</td><td>{a.target ?? '—'}</td></tr>)}</tbody></table></div>}</Panel></>;
}
