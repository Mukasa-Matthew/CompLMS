import { describe, expect, it } from 'vitest';
import { apiPath, PAGE_SIZE, parseQuery, toHash } from './deviceQuery';

describe('device list query', () => {
  it('reads filters, sort and page from the address, with defaults', () => {
    expect(parseQuery('')).toEqual({ search: '', status: '', location: '', os: '', sort: 'status', dir: 'asc', page: 1 });
    expect(parseQuery('status=offline&location=Lab%201&sort=cpu&dir=desc&page=3&search=dell')).toEqual({
      search: 'dell', status: 'offline', location: 'Lab 1', os: '', sort: 'cpu', dir: 'desc', page: 3,
    });
  });

  it('ignores unknown sort keys, directions and bad page numbers', () => {
    expect(parseQuery('sort=password&dir=up&page=-2')).toMatchObject({ sort: 'status', dir: 'asc', page: 1 });
  });

  it('builds the API path with one page of rows', () => {
    const path = apiPath({ search: 'dell', status: 'offline', location: '', os: '', sort: 'cpu', dir: 'desc', page: 3 });
    const query = new URLSearchParams(path.split('?')[1]);
    expect(path.startsWith('devices?')).toBe(true);
    expect(Object.fromEntries(query)).toEqual({ search: 'dell', status: 'offline', sort: 'cpu', dir: 'desc', limit: String(PAGE_SIZE), offset: String(2 * PAGE_SIZE) });
  });

  it('keeps the address short by leaving defaults out', () => {
    expect(toHash({ search: '', status: '', location: '', os: '', sort: 'status', dir: 'asc', page: 1 })).toBe('#/devices');
    expect(toHash({ search: '', status: 'offline', location: '-', os: '', sort: 'status', dir: 'asc', page: 2 })).toBe('#/devices?status=offline&location=-&page=2');
  });
  it('preserves an operating-system filter in the address and server query', () => {
    const query = parseQuery('os=Windows+11');
    expect(toHash(query)).toBe('#/devices?os=Windows+11');
    expect(new URLSearchParams(apiPath(query).split('?')[1]).get('os')).toBe('Windows 11');
  });
});
