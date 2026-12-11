import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { api, type DeviceDetail as Detail } from '../api';
import { axeViolations } from '../test/axe';
import { DeviceDetail } from './DeviceDetail';

function detail(device: Partial<Detail['device']> = {}): Detail {
  return {
    device: {
      id: 'd1', hostname: 'ML1-PC01', status: 'online', location: 'Main Lab 1', manufacturer: 'Dell', model: 'OptiPlex', serialNumber: 'SN1', osName: 'Windows 11', osVersion: '24H2',
      cpuName: null, memoryTotalBytes: null, ipAddress: '10.0.0.5', diskHealth: 'Healthy', cpuPercent: 10, memoryPercent: 20, maxDiskUsagePercent: 30, lastSeenAt: new Date().toISOString(),
      lastHeartbeatAt: null, agentVersion: '1.4.0', statusReasons: [], pendingQueueItems: 0, clockSkewSeconds: null, reEnrollmentRequestedAt: null, reEnrollmentRequestedFromIp: null, reEnrollmentApprovedUntil: null,
      ...device,
    },
    notes: null, installationId: 'i', previousInstallationId: null, enrolledAt: new Date().toISOString(), credentialIssuedAt: new Date().toISOString(), lastIpAddress: null, uptimeSeconds: 3600,
    logicalProcessors: 8, primaryMacAddress: null, softwareCount: 120, lastTelemetryAt: null, hardware: null, softwareCollectedAt: null, softwareIssues: null,
  };
}

describe('Computer detail', () => {
  it('approves a pending re-enrollment only after confirming, showing where it came from', async () => {
    vi.spyOn(api, 'get').mockResolvedValue(detail({ reEnrollmentRequestedAt: new Date().toISOString(), reEnrollmentRequestedFromIp: '10.9.9.9' }));
    const post = vi.spyOn(api, 'post').mockResolvedValue(undefined);
    const { container } = render(<DeviceDetail id="d1" tab="summary" />);

    expect(await screen.findByText('This computer asked for a new key')).toBeInTheDocument();
    expect(screen.getByText(/from 10\.9\.9\.9/)).toBeInTheDocument();
    expect(await axeViolations(container)).toEqual([]);

    await userEvent.click(screen.getByRole('button', { name: 'Review and approve' }));
    expect(post).not.toHaveBeenCalled();
    await userEvent.click(screen.getByRole('button', { name: 'Approve new key' }));
    expect(post).toHaveBeenCalledWith('devices/d1/approve-reenrollment');
  });

  it('warns when the computer is still connecting with its current key', async () => {
    const requested = new Date(Date.now() - 60_000).toISOString();
    vi.spyOn(api, 'get').mockResolvedValue(detail({ reEnrollmentRequestedAt: requested, lastHeartbeatAt: new Date().toISOString() }));
    render(<DeviceDetail id="d1" tab="summary" />);
    expect(await screen.findByText(/still connecting with its current key/)).toBeInTheDocument();
  });

  it('deletes only after confirming', async () => {
    vi.spyOn(api, 'get').mockResolvedValue(detail());
    const del = vi.spyOn(api, 'del').mockResolvedValue(undefined);
    render(<DeviceDetail id="d1" tab="summary" />);
    await userEvent.click(await screen.findByRole('button', { name: 'Delete' }));
    expect(del).not.toHaveBeenCalled();
    await userEvent.click(screen.getByRole('button', { name: 'Delete computer' }));
    await waitFor(() => expect(del).toHaveBeenCalledWith('devices/d1'));
    expect(window.location.hash).toBe('#/devices');
  });

  it('blocks a computer after confirming', async () => {
    vi.spyOn(api, 'get').mockResolvedValue(detail());
    const post = vi.spyOn(api, 'post').mockResolvedValue(undefined);
    render(<DeviceDetail id="d1" tab="summary" />);
    await userEvent.click(await screen.findByRole('button', { name: 'Block' }));
    await userEvent.click(screen.getByRole('button', { name: 'Block computer' }));
    expect(post).toHaveBeenCalledWith('devices/d1/block');
  });

  it('marks the open section', async () => {
    vi.spyOn(api, 'get').mockImplementation(async (path: string) => (path === 'devices/d1' ? detail() : { collectedAt: null, applications: [] }));
    render(<DeviceDetail id="d1" tab="software" />);
    expect(await screen.findByRole('link', { name: 'Software' })).toHaveAttribute('aria-current', 'page');
    expect(await screen.findByText('No applications reported')).toBeInTheDocument();
  });
});
