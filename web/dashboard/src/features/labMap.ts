import type { Status } from '../ui/Status';

export interface MapEntry {
  id: string;
  hostname: string;
  location: string | null;
  status: Status;
}

export interface Lab {
  label: string;
  /** Value for the computer list's location filter ("-" means unassigned). */
  filter: string;
  computers: MapEntry[];
  counts: Record<Status, number>;
  summary: string;
}

const order: Status[] = ['offline', 'degraded', 'blocked', 'online'];
const words: Record<Status, string> = { online: 'online', degraded: 'need attention', offline: 'offline', blocked: 'blocked' };
const word = (s: Status, n: number) => (s === 'degraded' && n === 1 ? 'needs attention' : words[s]);

/** Groups computers into labs for the lab map: problems first inside each lab, unassigned computers last. */
export function groupLabs(entries: MapEntry[]): Lab[] {
  const byLocation = new Map<string, MapEntry[]>();
  for (const entry of entries) {
    const key = entry.location?.trim() || '';
    byLocation.set(key, [...(byLocation.get(key) ?? []), entry]);
  }

  return [...byLocation.entries()]
    .sort(([a], [b]) => (a === '' ? 1 : b === '' ? -1 : a.localeCompare(b, undefined, { numeric: true })))
    .map(([location, computers]) => {
      const counts: Record<Status, number> = { online: 0, degraded: 0, offline: 0, blocked: 0 };
      for (const c of computers) counts[c.status]++;
      const sorted = [...computers].sort(
        (a, b) => order.indexOf(a.status) - order.indexOf(b.status) || a.hostname.localeCompare(b.hostname, undefined, { numeric: true }),
      );
      const parts = (['online', 'degraded', 'offline', 'blocked'] as Status[]).filter((s) => counts[s] > 0).map((s) => `${counts[s]} ${word(s, counts[s])}`);
      return {
        label: location || 'Unassigned',
        filter: location || '-',
        computers: sorted,
        counts,
        summary: `${computers.length} computer${computers.length === 1 ? '' : 's'}: ${parts.join(', ')}`,
      };
    });
}
