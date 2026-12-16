export const PAGE_SIZE = 100;

export const sortKeys = ['status', 'hostname', 'location', 'lastSeen', 'cpu', 'memory', 'disk'] as const;
export type SortKey = (typeof sortKeys)[number];
export type Direction = 'asc' | 'desc';

export interface DeviceQuery {
  search: string;
  status: string;
  location: string;
  os: string;
  sort: SortKey;
  dir: Direction;
  page: number;
}

const defaults: DeviceQuery = { search: '', status: '', location: '', os: '', sort: 'status', dir: 'asc', page: 1 };

/** Reads the computer list's state from the hash query ("#/devices?status=offline&page=2"). */
export function parseQuery(query: string): DeviceQuery {
  const q = new URLSearchParams(query);
  const sort = q.get('sort');
  const dir = q.get('dir');
  const page = Number(q.get('page'));
  return {
    search: q.get('search') ?? '',
    status: q.get('status') ?? '',
    location: q.get('location') ?? '',
    os: q.get('os') ?? '',
    sort: (sortKeys as readonly string[]).includes(sort ?? '') ? (sort as SortKey) : defaults.sort,
    dir: dir === 'desc' || dir === 'asc' ? dir : defaults.dir,
    page: Number.isInteger(page) && page > 0 ? page : 1,
  };
}

export function currentQuery(): DeviceQuery {
  return parseQuery(window.location.hash.split('?')[1] ?? '');
}

/** The address for a list state; defaults are left out so links stay short. */
export function toHash(query: DeviceQuery): string {
  const q = new URLSearchParams();
  if (query.search) q.set('search', query.search);
  if (query.status) q.set('status', query.status);
  if (query.location) q.set('location', query.location);
  if (query.os) q.set('os', query.os);
  if (query.sort !== defaults.sort) q.set('sort', query.sort);
  if (query.dir !== defaults.dir) q.set('dir', query.dir);
  if (query.page !== 1) q.set('page', String(query.page));
  const qs = q.toString();
  return `#/devices${qs ? `?${qs}` : ''}`;
}

/** The server request for one page of the list. */
export function apiPath(query: DeviceQuery): string {
  const q = new URLSearchParams();
  if (query.search) q.set('search', query.search);
  if (query.status) q.set('status', query.status);
  if (query.location) q.set('location', query.location);
  if (query.os) q.set('os', query.os);
  q.set('sort', query.sort);
  q.set('dir', query.dir);
  q.set('limit', String(PAGE_SIZE));
  q.set('offset', String((query.page - 1) * PAGE_SIZE));
  return `devices?${q}`;
}
