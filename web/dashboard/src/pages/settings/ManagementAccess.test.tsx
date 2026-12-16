import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { api } from '../../api';
import { DeviceManagement } from '../../features/DeviceManagement';
import type { ManagementStatus, ManagementTask, SigningKey } from '../../features/management';
import { ManagementAccess } from './ManagementAccess';

const inactive: ManagementStatus = {
  executionEnabled: false, dispatchConfigured: true, status: 'RecoveryRequired', generation: null, recoveryRequired: true, recoveryStartedAt: null,
  activatedAt: null, activeKeyId: null, activeKeyUsable: false, blockers: ['No signing key is active.'], enabledTaskTypes: ['RefreshInventory'], privilegedExecutionEnabled: false,
  awaitingWindowsVerification: ['LockWorkstation', 'RestartDevice'],
};
const active: ManagementStatus = { ...inactive, executionEnabled: true, status: 'Active', generation: 'g1', activeKeyId: 'A'.repeat(64), activeKeyUsable: true, blockers: [] };
const key: SigningKey = { keyId: 'B'.repeat(64), state: 'Pending', createdAt: '2026-12-11T10:00:00Z', createdBy: 'local-operator', activatedAt: null, retiredAt: null, revokedAt: null, publicKey: 'MFkw' };
const task: ManagementTask = {
  id: 't1', deviceId: 'd1', hostname: 'LAB-PC01', type: 'RefreshInventory', state: 'Succeeded', createdAt: '2026-12-11T10:00:00Z', createdBy: 'admin', expiresAt: '2026-12-11T11:00:00Z',
  updatedAt: null, leasedAt: null, startedAt: null, completedAt: '2026-12-11T10:01:00Z', progressPercent: 100, progressMessage: null, outcome: 'Succeeded', resultCode: 'InventoryQueued',
  resultDetail: 'Hardware: Submitted; software: Submitted', signingKeyId: 'A'.repeat(64),
};

function mockApi(status: ManagementStatus, extra: Record<string, unknown> = {}) {
  return vi.spyOn(api, 'get').mockImplementation(async (path) => {
    if (path in extra) return extra[path];
    if (path === 'users') return [{ id: 'user-1', username: 'alex' }];
    if (path === 'management/roles') return [{ userId: 'user-1', role: 'ManagementAdministrator' }];
    if (path === 'management/keys') return [key];
    if (path.startsWith('management/tasks')) return [task];
    if (path === 'management/devices') return [];
    return status;
  });
}

afterEach(() => vi.restoreAllMocks());

describe('management access', () => {
  it('shows an anchor mismatch and preserves the management blocker', async () => {
    mockApi({ ...inactive, anchorStatus: 'Mismatch', blockers: ['Recovery integrity cannot be established.'] });
    render(<ManagementAccess />);
    expect(await screen.findByText('State does not match the database')).toBeInTheDocument();
    expect(screen.getByText('Recovery integrity cannot be established.')).toBeInTheDocument();
  });

  it('shows server-provided roles and grants the selected role', async () => {
    mockApi(inactive);
    const post = vi.spyOn(api, 'post').mockResolvedValue(undefined);
    const user = userEvent.setup();
    render(<ManagementAccess />);
    expect(await screen.findByText('Not active')).toBeInTheDocument();
    expect(screen.getByText('No signing key is active.')).toBeInTheDocument();
    expect(screen.getAllByText('Management administrator').length).toBeGreaterThan(0);
    await user.click(screen.getByRole('button', { name: 'Grant role' }));
    await waitFor(() => expect(post).toHaveBeenCalledWith('management/roles/grant', { userId: 'user-1', role: 'ManagementAuditor' }));
  });

  it('activates a signing key only after confirmation and shows task results', async () => {
    mockApi(active);
    const post = vi.spyOn(api, 'post').mockResolvedValue(undefined);
    const user = userEvent.setup();
    render(<ManagementAccess />);
    const keys = await screen.findByRole('region', { name: 'Task signing keys table' });
    await user.click(within(keys).getByRole('button', { name: 'Activate' }));
    expect(post).not.toHaveBeenCalled();
    await user.click(screen.getByRole('button', { name: 'Activate key' }));
    await waitFor(() => expect(post).toHaveBeenCalledWith(`management/keys/${key.keyId}/activate`));
    const tasks = screen.getByRole('region', { name: 'Management tasks table' });
    expect(within(tasks).getByText('Succeeded · InventoryQueued')).toBeInTheDocument();
    expect(screen.getByText('Lock, Restart')).toBeInTheDocument();
  });

  it('stops and explains when an agent reports newer state than the server', async () => {
    mockApi({ ...active, executionEnabled: false, status: 'RollbackDetected', epoch: 4, trustSequence: 9, rollbackDetectedAt: '2026-12-11T10:05:00Z', blockers: ['A computer reported a newer management epoch.'] });
    render(<ManagementAccess />);
    expect(await screen.findByText('Stopped: database rollback detected')).toBeInTheDocument();
    expect(screen.getByText('A computer has seen newer management state than this server')).toBeInTheDocument();
    expect(screen.getByText('9')).toBeInTheDocument();
  });
});

describe('computer remote management', () => {
  it('explains why inventory refresh is unavailable', async () => {
    mockApi(active, { 'management/devices': [] });
    render(<DeviceManagement deviceId="d1" hostname="LAB-PC01" />);
    expect(await screen.findByText(/has not enabled remote management/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Refresh inventory' })).toBeDisabled();
  });

  it('sends a confirmed inventory refresh to a computer that allows it', async () => {
    mockApi(active, { 'management/devices': [{ id: 'd1', hostname: 'LAB-PC01', location: null, managementPolledAt: new Date().toISOString(), managementProtocol: 2, managementCapabilities: 'RefreshInventory', isBlocked: false }] });
    const post = vi.spyOn(api, 'post').mockResolvedValue(undefined);
    const user = userEvent.setup();
    render(<DeviceManagement deviceId="d1" hostname="LAB-PC01" />);
    await user.click(await screen.findByRole('button', { name: 'Refresh inventory' }));
    await user.click(screen.getByRole('button', { name: 'Send task' }));
    await waitFor(() => expect(post).toHaveBeenCalledWith('management/tasks', { deviceId: 'd1', type: 'RefreshInventory' }));
  });

  it('is hidden from administrators without a management role', async () => {
    vi.spyOn(api, 'get').mockRejectedValue(new Error('Request failed (403)'));
    const { container } = render(<DeviceManagement deviceId="d1" hostname="LAB-PC01" />);
    await waitFor(() => expect(api.get).toHaveBeenCalled());
    expect(container).toBeEmptyDOMElement();
  });
});
