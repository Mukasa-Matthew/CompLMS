import { useState } from 'react';
import { AlertTriangle, Bell, CheckCheck, Clock3 } from 'lucide-react';
import { DropdownMenu } from 'radix-ui';
import type { Overview } from '../api';
import { ago, reasonLabel } from '../format';
import { useApi } from '../hooks';
import { link } from '../router';

type Notice = { key: string; title: string; description: string; at: string | null; href: string; kind: 'alert' | 'change' };

export function NotificationCentre({ username }: { username: string }) {
  const storageKey = `labmonitor.notifications.read.${username}`;
  const [read, setRead] = useState<string[]>(() => { try { const saved: unknown = JSON.parse(localStorage.getItem(storageKey) ?? '[]'); return Array.isArray(saved) ? saved.filter((v): v is string => typeof v === 'string') : []; } catch { return []; } });
  const { data, error, loading } = useApi<Overview>('overview', 30);
  const requests: Notice[] = (data?.reEnrollmentRequests ?? []).map((d) => ({ key: `approval:${d.id}:${d.reEnrollmentRequestedAt}`, title: `${d.hostname} needs approval`, description: `${d.location ?? 'Unassigned lab'} · Re-enrollment requested`, at: d.reEnrollmentRequestedAt, href: link('devices', d.id), kind: 'alert' }));
  const attention: Notice[] = (data?.attention ?? []).map((d) => ({ key: `attention:${d.id}:${d.status}:${d.status === 'offline' ? d.lastSeenAt : `${d.diskHealth}:${Math.floor((d.maxDiskUsagePercent ?? 0) / 10)}:${d.statusReasons.join(',')}`}`, title: d.hostname, description: `${d.location ?? 'Unassigned lab'} · ${d.status === 'offline' ? 'Computer is offline' : d.diskHealth === 'Warning' || d.diskHealth === 'Unhealthy' ? 'Disk health warning' : (d.maxDiskUsagePercent ?? 0) >= 90 ? 'Drive is over 90% full' : d.statusReasons.map(reasonLabel).join(', ') || 'Needs attention'}`, at: d.lastSeenAt, href: link('devices', d.id), kind: 'alert' }));
  const changes: Notice[] = (data?.recentChanges ?? []).map((c) => ({ key: `change:${c.id}`, title: c.summary, description: [c.hostname, c.location].filter(Boolean).join(' · '), at: c.detectedAt, href: link('devices', c.deviceId, 'changes'), kind: 'change' }));
  const notices = [...requests, ...attention, ...changes];
  const unread = notices.filter((n) => !read.includes(n.key)).length;
  const mark = (keys: string[]) => { const next = [...new Set([...read, ...keys])].slice(-500); setRead(next); try { localStorage.setItem(storageKey, JSON.stringify(next)); } catch { /* The menu remains usable for this session. */ } };
  return <DropdownMenu.Root><DropdownMenu.Trigger aria-label={unread ? `Notifications, ${unread} unread` : 'Notifications'} className="relative grid size-10 place-items-center rounded-full border border-line bg-surface text-ink hover:bg-primary-soft"><Bell className="size-5" aria-hidden="true" />{unread > 0 && <span className="absolute top-1.5 right-1.5 size-2.5 rounded-full border-2 border-surface bg-brand-red" />}</DropdownMenu.Trigger>
    <DropdownMenu.Portal><DropdownMenu.Content align="end" sideOffset={10} className="z-50 w-96 max-w-[calc(100vw-2rem)] rounded-lg border border-line bg-surface p-2 shadow-lg">
      <div className="flex items-center justify-between gap-3 border-b border-line px-3 py-3"><div><p className="font-semibold text-ink">Notifications</p><p className="text-xs text-muted">{unread} unread · This browser</p></div>{unread > 0 && <button type="button" className="flex items-center gap-1 text-xs font-medium text-primary hover:underline" onClick={() => mark(notices.map((n) => n.key))}><CheckCheck className="size-4" />Mark all read</button>}</div>
      {loading && !data ? <p className="p-4 text-sm text-muted">Loading updates…</p> : error && !data ? <p className="p-4 text-sm text-muted">Updates are unavailable right now.</p> : notices.length === 0 ? <p className="p-4 text-sm text-muted">No alerts or changes to show.</p> : <div className="max-h-96 overflow-y-auto">{notices.map((n) => { const isUnread = !read.includes(n.key); const Icon = n.kind === 'alert' ? AlertTriangle : Clock3; return <div key={n.key} className={`flex items-start gap-2 rounded-md p-3 ${isUnread ? 'bg-primary-soft/60' : ''}`}><Icon className={`mt-0.5 size-4 shrink-0 ${n.kind === 'alert' ? 'text-degraded-ink' : 'text-primary'}`} aria-hidden="true" /><div className="min-w-0 flex-1"><a href={n.href} onClick={() => mark([n.key])} className="block break-words text-sm font-medium text-ink no-underline hover:underline">{n.title}</a><p className="mt-0.5 text-xs text-muted">{n.description}{n.at && <> · {ago(n.at)}</>}</p></div>{isUnread && <button type="button" onClick={() => mark([n.key])} className="shrink-0 text-xs font-medium text-primary hover:underline" aria-label={`Mark ${n.title} as read`}>Mark read</button>}</div>; })}</div>}
      <DropdownMenu.Item asChild><a href={link('changes')} className="block border-t border-line px-3 py-3 text-center text-sm font-semibold no-underline outline-none data-[highlighted]:bg-primary-soft">View all changes</a></DropdownMenu.Item>
    </DropdownMenu.Content></DropdownMenu.Portal></DropdownMenu.Root>;
}
