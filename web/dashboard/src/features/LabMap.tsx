import { useState } from 'react';
import { link } from '../router';
import { StatusGlyph, statusMeta } from '../ui/Status';
import { groupLabs, type MapEntry } from './labMap';

export function LabMap({ entries }: { entries: MapEntry[] }) {
  const labs = groupLabs(entries);
  const [selected, setSelected] = useState('');
  const visible = selected ? labs.filter((lab) => lab.filter === selected) : labs;
  return <div className="p-4">
    <label className="mb-4 flex items-center justify-end gap-2 text-xs font-medium text-muted">Filter labs
      <select value={selected} onChange={(e) => setSelected(e.target.value)} className="control !w-auto" aria-label="Filter labs">
        <option value="">All labs</option>{labs.map((lab) => <option key={lab.filter} value={lab.filter}>{lab.label}</option>)}
      </select>
    </label>
    <ul className={visible.length === 1 ? 'grid gap-3' : 'grid gap-3 sm:grid-cols-2 2xl:grid-cols-3'}>{visible.map((lab) => <li key={lab.filter} className="min-w-0 rounded-md border border-line bg-subtle p-4">
      <div className="flex items-start justify-between gap-2"><div><a href={`${link('devices')}?location=${encodeURIComponent(lab.filter)}`} className="font-semibold no-underline hover:underline">{lab.label}</a><p className="mt-1 text-xs text-muted">{lab.computers.length} computer{lab.computers.length === 1 ? '' : 's'}</p></div><span className="text-sm font-semibold text-primary">{Math.round(lab.counts.online / lab.computers.length * 100)}%</span></div>
      <p className="mt-3 text-xs leading-relaxed text-muted">{lab.counts.online} online · {lab.counts.offline} offline · {lab.counts.degraded} need attention · {lab.counts.blocked} blocked</p>
      <div className="mt-3 flex max-h-28 flex-wrap gap-1 overflow-y-auto" aria-label={`Computers in ${lab.label}`}>{lab.computers.map((c) => <a key={c.id} href={link('devices', c.id)} title={`${c.hostname} – ${statusMeta[c.status].label}`} aria-label={`${c.hostname}, ${statusMeta[c.status].label}`} className="grid size-6 place-items-center rounded hover:bg-primary-soft focus-visible:outline-primary"><StatusGlyph status={c.status} size={11} /></a>)}</div>
    </li>)}</ul>
    {visible.length === 0 && <p className="py-5 text-center text-sm text-muted">No labs to display.</p>}
  </div>;
}
