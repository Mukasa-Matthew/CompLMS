import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { api, type DeviceRow } from '../api';
import { axeViolations } from '../test/axe';
import { Devices } from './Devices';

const row = (hostname: string, extra: Partial<DeviceRow> = {}): DeviceRow => ({
  id: hostname, hostname, status: 'online', location: 'Lab 1', manufacturer: 'Dell', model: 'OptiPlex', serialNumber: null, osName: 'Microsoft Windows 11 Pro', osVersion: '24H2',
  cpuName: null, memoryTotalBytes: null, ipAddress: '10.0.0.5', diskHealth: 'Healthy', cpuPercent: 12, memoryPercent: 40, maxDiskUsagePercent: 55, lastSeenAt: new Date().toISOString(),
  lastHeartbeatAt: null, agentVersion: '1', statusReasons: [], pendingQueueItems: 0, clockSkewSeconds: null, reEnrollmentRequestedAt: null, reEnrollmentRequestedFromIp: null, reEnrollmentApprovedUntil: null,
  ...extra,
});

function mockApi(total = 2) {
  return vi.spyOn(api, 'get').mockImplementation(async (path: string) => {
    if (path === 'overview') return { total: 2, online: 2, degraded: 0, offline: 0, blocked: 0, locations: [{ location: 'Lab 1', total: 2, online: 2 }] };
    return { rows: [row('PC-01'), row('PC-02', { reEnrollmentRequestedAt: new Date().toISOString() })], total };
  });
}

describe('Computers page', () => {
  it('asks the server for the first page, problems first, and lists the computers', async () => {
    const get = mockApi();
    const { container } = render(<Devices />);
    expect(await screen.findByRole('link', { name: 'PC-01' })).toBeInTheDocument();
    const path = get.mock.calls.map(([p]) => p).find((p) => p.startsWith('devices?'))!;
    expect(Object.fromEntries(new URLSearchParams(path.split('?')[1]))).toMatchObject({ sort: 'status', dir: 'asc', limit: '100', offset: '0' });
    expect(screen.getByText('Needs approval')).toBeInTheDocument();
    expect(screen.getByText('Showing 1–2 of 2')).toBeInTheDocument();
    expect(await axeViolations(container)).toEqual([]);
  });

  it('sorts by a column when its header is pressed, and again reverses it', async () => {
    const get = mockApi();
    render(<Devices />);
    await screen.findByRole('link', { name: 'PC-01' });

    await userEvent.click(screen.getByRole('button', { name: 'CPU' }));
    await waitFor(() => expect(get.mock.calls.some(([p]) => p.includes('sort=cpu&dir=asc'))).toBe(true));
    expect(screen.getByRole('columnheader', { name: /CPU/ })).toHaveAttribute('aria-sort', 'ascending');
    expect(window.location.hash).toBe('#/devices?sort=cpu');

    await userEvent.click(screen.getByRole('button', { name: 'CPU' }));
    await waitFor(() => expect(get.mock.calls.some(([p]) => p.includes('sort=cpu&dir=desc'))).toBe(true));
  });

  it('pages through large lists', async () => {
    const get = mockApi(250);
    render(<Devices />);
    await screen.findByText('Showing 1–100 of 250');
    await userEvent.click(screen.getByRole('button', { name: 'Next' }));
    await waitFor(() => expect(get.mock.calls.some(([p]) => p.includes('offset=100'))).toBe(true));
    expect(screen.getByText('Page 2 of 3')).toBeInTheDocument();
  });

  it('follows status filters given in the address', async () => {
    window.location.hash = '#/devices?status=offline';
    const get = mockApi();
    render(<Devices />);
    await screen.findByRole('link', { name: 'PC-01' });
    expect(get.mock.calls.some(([p]) => p.includes('status=offline'))).toBe(true);
    expect(screen.getByRole('combobox', { name: 'Status' })).toHaveValue('offline');
  });
});
