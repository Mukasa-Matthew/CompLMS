import { describe, expect, it } from 'vitest';
import { chartPoints } from './AvailabilityTrends';

describe('availability chart data', () => {
  it('preserves zero and unknown values and breaks lines across missing observations', () => {
    const points = chartPoints([
      { timestamp: '2026-12-11T10:00:00Z', total: 3, online: 0, percentage: 0 },
      { timestamp: '2026-12-11T10:05:00Z', total: 0, online: 0, percentage: null },
      { timestamp: '2026-12-11T10:20:00Z', total: 3, online: 3, percentage: 100 },
    ]);
    expect(points.map((point) => point.value)).toEqual([0, null, null, 100]);
  });
});
