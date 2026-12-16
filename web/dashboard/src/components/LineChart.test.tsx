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

  it('does not draw a line across a missing interval and shows isolated observations', () => {
    const { container } = render(<LineChart times={[t0, t0 + 60_000, t0 + 3_600_000]} series={[{ key: 'cpu', label: 'CPU', color: '#2563eb', values: [10, 20, 80] }]} maxGapMs={5 * 60_000} />);
    const lines = container.querySelectorAll('path[stroke="#2563eb"]');
    expect(lines).toHaveLength(1);
    expect(container.querySelectorAll('circle[stroke="#2563eb"]').length).toBeGreaterThanOrEqual(1);
  });

  it('detects a long outage from two differently spaced intervals', () => {
    const { container } = render(<LineChart times={[t0, t0 + 60_000, t0 + 3_600_000]} series={[{ key: 'cpu', label: 'CPU', color: '#2563eb', values: [10, 20, 80] }]} />);
    expect(container.querySelectorAll('path[stroke="#2563eb"]')).toHaveLength(1);
    expect(container.querySelectorAll('circle[stroke="#2563eb"]').length).toBeGreaterThanOrEqual(1);
  });

  it('does not treat null observations as zero', () => {
    const { container } = render(<LineChart times={[t0, t0 + 60_000, t0 + 120_000]} series={[{ key: 'cpu', label: 'CPU', color: '#2563eb', values: [10, null, 80] }]} />);
    expect(container.querySelectorAll('path[stroke="#2563eb"]')).toHaveLength(0);
    expect(container.querySelectorAll('circle[stroke="#2563eb"]')).toHaveLength(2);
  });

  it('skips missing range boundaries when navigating with the keyboard', () => {
    render(<LineChart times={[t0, t0 + 60_000, t0 + 120_000, t0 + 180_000]} series={[{ key: 'cpu', label: 'CPU', color: '#2563eb', values: [null, 10, 80, null] }]} />);
    const chart = screen.getByRole('group', { name: /Performance chart/ });
    fireEvent.keyDown(chart, { key: 'End' });
    expect(screen.getByRole('status')).toHaveTextContent('CPU: 80.0%');
    fireEvent.keyDown(chart, { key: 'Home' });
    expect(screen.getByRole('status')).toHaveTextContent('CPU: 10.0%');
  });
});
