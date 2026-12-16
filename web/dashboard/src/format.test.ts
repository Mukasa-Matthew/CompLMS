import { describe, expect, it, vi } from 'vitest';
import { ago, bytes, duration, percent, reasonLabel } from './format';

describe('format', () => {
  it('shows sizes in binary units like Windows Explorer', () => {
    expect(bytes(512)).toBe('512 B');
    expect(bytes(8 * 1024 ** 3)).toBe('8.0 GB');
    expect(bytes(512 * 1024 ** 3)).toBe('512 GB');
    expect(bytes(null)).toBe('—');
  });

  it('rounds percentages', () => {
    expect(percent(42.6)).toBe('43%');
    expect(percent(undefined)).toBe('—');
  });

  it('says how long ago something happened', () => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date('2026-12-11T12:00:00Z'));
    expect(ago('2026-12-11T11:59:50Z')).toBe('just now');
    expect(ago('2026-12-11T11:50:00Z')).toBe('10 min ago');
    expect(ago('2026-12-11T09:00:00Z')).toBe('3 h ago');
    expect(ago('2026-12-09T12:00:00Z')).toBe('2 d ago');
    expect(ago(null)).toBe('never');
    vi.useRealTimers();
  });

  it('writes durations in days, hours and minutes', () => {
    expect(duration(90061)).toBe('1 d 1 h');
    expect(duration(3720)).toBe('1 h 2 min');
    expect(duration(null)).toBe('—');
  });

  it('explains status reasons in words and keeps unknown ones', () => {
    expect(reasonLabel('low-disk-space')).toBe('A drive is almost full');
    expect(reasonLabel('something-new')).toBe('something-new');
  });
});
