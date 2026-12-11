import { fireEvent, render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { LineChart, seriesStats } from './LineChart';

describe('seriesStats', () => {
  it('gives average and peak, ignoring gaps', () => {
    expect(seriesStats([10, null, 30, 20])).toEqual({ average: 20, peak: 30 });
  });
  it('is empty when there is no data', () => {
    expect(seriesStats([null, null])).toBeNull();
  });
});

describe('LineChart', () => {
  const t0 = Date.UTC(2026, 11, 11, 8, 0);
  const props = {
    times: [t0, t0 + 60_000, t0 + 120_000],
    series: [{ key: 'cpu', label: 'CPU', color: '#2563eb', values: [10, 50, 30] }],
  };

  it('can be read with the keyboard, one sample at a time', () => {
    render(<LineChart {...props} />);
    const chart = screen.getByRole('group', { name: /Performance chart/ });
    fireEvent.keyDown(chart, { key: 'ArrowRight' });
    expect(screen.getByRole('status')).toHaveTextContent('CPU: 10.0%');
    fireEvent.keyDown(chart, { key: 'ArrowRight' });
    expect(screen.getByRole('status')).toHaveTextContent('CPU: 50.0%');
    fireEvent.keyDown(chart, { key: 'End' });
    expect(screen.getByRole('status')).toHaveTextContent('CPU: 30.0%');
    fireEvent.keyDown(chart, { key: 'Home' });
    expect(screen.getByRole('status')).toHaveTextContent('CPU: 10.0%');
  });
});
