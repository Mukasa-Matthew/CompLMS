import { useEffect, useId, useRef, useState } from 'react';
import { Box, Clock3, Laptop, MapPin, Search, X } from 'lucide-react';
import { api } from '../api';
import { link } from '../router';
import { OperatingSystemIcon, SoftwareIcon } from '../ui/InventoryIcons';

type Result = { label: string; description: string; href: string; group: string; publisher?: string | null; osName?: string | null };
type SearchResponse = {
  computers: { id: string; hostname: string; location: string | null; primaryIpAddress: string | null; osName: string | null }[];
  labs: string[];
  software: { name: string; publisher: string | null; version: string | null }[];
  changes: { id: number; deviceId: string; hostname: string; summary: string }[];
};

export function GlobalSearch() {
  const [query, setQuery] = useState('');
  const [results, setResults] = useState<Result[]>([]);
  const [open, setOpen] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(false);
  const [active, setActive] = useState(-1);
  const [mobileOpen, setMobileOpen] = useState(false);
  const input = useRef<HTMLInputElement>(null);
  const root = useRef<HTMLDivElement>(null);
  const generation = useRef(0);
  const listId = useId();

  useEffect(() => {
    const listener = (event: KeyboardEvent) => {
      if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'k') { event.preventDefault(); setMobileOpen(true); requestAnimationFrame(() => input.current?.focus()); }
      if (event.key === 'Escape') { setOpen(false); setMobileOpen(false); }
    };
    const dismiss = (event: PointerEvent) => { if (!root.current?.contains(event.target as Node)) setOpen(false); };
    window.addEventListener('keydown', listener); document.addEventListener('pointerdown', dismiss);
    return () => { window.removeEventListener('keydown', listener); document.removeEventListener('pointerdown', dismiss); };
  }, []);

  useEffect(() => {
    const term = query.trim();
    const current = ++generation.current;
    if (term.length < 2) return;
    const timer = window.setTimeout(() => {
      setBusy(true); setError(false);
      api.get<SearchResponse>(`search?q=${encodeURIComponent(term)}`).then((data) => {
        if (generation.current !== current) return;
        setResults([
          ...data.computers.map((d) => ({ group: 'Computers', label: d.hostname, description: [d.location, d.primaryIpAddress, d.osName].filter(Boolean).join(' · '), href: link('devices', d.id), osName: d.osName })),
          ...data.labs.map((name) => ({ group: 'Labs', label: name, description: 'View computers in this lab', href: `${link('devices')}?location=${encodeURIComponent(name)}` })),
          ...data.software.map((s) => ({ group: 'Software', label: s.name, publisher: s.publisher, description: [s.publisher, s.version].filter(Boolean).join(' · '), href: `${link('software')}?search=${encodeURIComponent(s.name)}` })),
          ...data.changes.map((c) => ({ group: 'Changes', label: c.summary, description: c.hostname, href: link('devices', c.deviceId, 'changes') })),
        ]); setActive(-1); setBusy(false);
      }).catch(() => { if (generation.current === current) { setResults([]); setError(true); setBusy(false); } });
    }, 300);
    return () => window.clearTimeout(timer);
  }, [query]);

  const choose = (href: string) => { window.location.hash = href; setOpen(false); setMobileOpen(false); setQuery(''); };
  const groups = ['Computers', 'Labs', 'Software', 'Changes'];
  const icons = { Computers: Laptop, Labs: MapPin, Software: Box, Changes: Clock3 };
  return <div ref={root} className="relative">
    <button type="button" aria-label="Open search" className="grid size-10 place-items-center rounded-full border border-line text-ink hover:bg-primary-soft md:hidden" onClick={() => { setMobileOpen(true); requestAnimationFrame(() => input.current?.focus()); }}><Search className="size-5" /></button>
    <div className={`${mobileOpen ? 'absolute right-0 top-0 z-50 flex w-[min(88vw,24rem)] bg-surface' : 'hidden md:flex'} relative items-center rounded-md border border-line bg-subtle`}>
      <Search className="pointer-events-none absolute left-3 size-4 text-muted" aria-hidden="true" />
      <input ref={input} type="search" role="combobox" aria-label="Global search" aria-autocomplete="list" aria-expanded={open && query.trim().length >= 2} aria-controls={listId} aria-activedescendant={active >= 0 ? `${listId}-${active}` : undefined} placeholder="Search computers, software, changes..." value={query} onFocus={() => setOpen(true)} onChange={(e) => { setQuery(e.target.value); setOpen(true); setResults([]); setBusy(e.target.value.trim().length >= 2); }} onKeyDown={(e) => { if (e.key === 'ArrowDown' && results.length) { e.preventDefault(); setOpen(true); setActive((i) => Math.min(i + 1, results.length - 1)); } else if (e.key === 'ArrowUp' && results.length) { e.preventDefault(); setActive((i) => Math.max(i - 1, 0)); } else if (e.key === 'Enter' && active >= 0 && results[active]) { e.preventDefault(); choose(results[active].href); } }} className="h-10 w-full min-w-0 rounded-md bg-transparent pr-9 pl-9 text-sm outline-none md:w-72 xl:w-96" />
      {mobileOpen && <button type="button" className="absolute right-2 md:hidden" aria-label="Close search" onClick={() => { setMobileOpen(false); setOpen(false); }}><X className="size-4" /></button>}
      {open && query.trim().length >= 2 && <div id={listId} role="listbox" className="absolute top-full right-0 z-50 mt-2 max-h-[60vh] w-full min-w-72 overflow-y-auto rounded-lg border border-line bg-surface p-2 shadow-lg" aria-label="Search results">
        {busy ? <p className="p-3 text-sm text-muted">Searching…</p> : error ? <p className="p-3 text-sm text-offline-ink">Search is unavailable. Try again.</p> : results.length === 0 ? <p className="p-3 text-sm text-muted">No results found.</p> : groups.map((group) => { const members = results.filter((item) => item.group === group); if (!members.length) return null; const Icon = icons[group as keyof typeof icons]; return <div key={group} role="group" aria-label={group}><p className="px-3 pt-2 text-xs font-semibold text-muted">{group}</p>{members.map((item) => { const index = results.indexOf(item); return <div key={`${item.group}-${index}`} id={`${listId}-${index}`} role="option" aria-selected={active === index} onMouseDown={(e) => e.preventDefault()} onClick={() => choose(item.href)} className={`flex cursor-pointer items-start gap-3 rounded-md p-3 text-sm ${active === index ? 'bg-primary-soft' : 'hover:bg-subtle'}`}>{group === 'Software' ? <SoftwareIcon name={item.label} publisher={item.publisher} size={24} /> : group === 'Computers' ? <OperatingSystemIcon name={item.osName} /> : <Icon className="mt-0.5 size-4 shrink-0 text-primary" aria-hidden="true" />}<div className="min-w-0"><p className="break-words font-medium text-ink">{item.label}</p>{item.description && <p className="mt-0.5 text-xs text-muted">{item.description}</p>}</div></div>; })}</div>; })}
      </div>}
    </div>
  </div>;
}
