import { describe, expect, it } from 'vitest';
import { groupLabs } from './labMap';

const pc = (hostname: string, location: string | null, status: 'online' | 'degraded' | 'offline' | 'blocked') => ({ id: hostname, hostname, location, status });

describe('groupLabs', () => {
  it('groups computers by lab, named labs alphabetically and unassigned last', () => {
    const labs = groupLabs([pc('c', null, 'online'), pc('b', 'Lab 2', 'online'), pc('a', 'Lab 1', 'offline')]);
    expect(labs.map((l) => l.label)).toEqual(['Lab 1', 'Lab 2', 'Unassigned']);
    expect(labs.map((l) => l.filter)).toEqual(['Lab 1', 'Lab 2', '-']);
  });

  it('counts each status and keeps problems first within a lab', () => {
    const [lab] = groupLabs([pc('pc-3', 'Lab 1', 'online'), pc('pc-1', 'Lab 1', 'offline'), pc('pc-2', 'Lab 1', 'degraded'), pc('pc-4', 'Lab 1', 'blocked')]);
    expect(lab?.counts).toEqual({ online: 1, degraded: 1, offline: 1, blocked: 1 });
    expect(lab?.computers.map((c) => c.hostname)).toEqual(['pc-1', 'pc-2', 'pc-4', 'pc-3']);
  });

  it('describes a lab in words for screen readers', () => {
    const [lab] = groupLabs([pc('a', 'Lab 1', 'online'), pc('b', 'Lab 1', 'online'), pc('c', 'Lab 1', 'offline')]);
    expect(lab?.summary).toBe('3 computers: 2 online, 1 offline');
  });

  it('treats a blank location as unassigned', () => {
    expect(groupLabs([pc('a', '', 'online')])[0]?.label).toBe('Unassigned');
  });
});
