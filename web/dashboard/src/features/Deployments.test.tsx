import { act, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { api } from '../api';
import { DeployDialog, DeploymentHistory, type DeploymentReadiness, type DeploymentRow } from './Deployments';

afterEach(() => vi.restoreAllMocks());

const devices = { total: 1, rows: [{ id: 'd1', hostname: 'LAB1-PC01', location: 'Lab 1', status: 'online' }] };
const readiness = (canDeploy: boolean): DeploymentReadiness => ({
  canDeploy,
  checks: [
    { name: 'Approval', status: 'Pass', detail: 'Approved and unchanged.' },
    { name: 'Disk', status: 'Warn', detail: 'About 3 GB free.' },
    ...(canDeploy ? [] : [{ name: 'Server', status: 'Fail' as const, detail: 'Software installation is awaiting Windows verification.' }]),
  ],
});

function mockGet(ready: DeploymentReadiness) {
  return vi.spyOn(api, 'get').mockImplementation(async (path: string) => (path.startsWith('devices?') ? devices : path.includes('/readiness') ? ready : []) as never);
}

describe('deploy dialog', () => {
  it('lists every check and refuses to send while anything blocks', async () => {
    const get = mockGet(readiness(false));
    const post = vi.spyOn(api, 'post');
    render(<DeployDialog versionId="v1" title="Install version 2.56" onClose={() => {}} onDeployed={() => {}} />);
    fireEvent.click(await screen.findByRole('button', { name: /LAB1-PC01/ }));
    const checks = await screen.findByRole('list', { name: 'Readiness checks' });
    expect(within(checks).getByText(/awaiting Windows verification/)).toBeInTheDocument();
    expect(within(checks).getByText(/About 3 GB free/)).toBeInTheDocument();
    expect(get).toHaveBeenCalledWith('catalog/versions/v1/readiness?deviceId=d1');
    expect(screen.getByRole('button', { name: 'Install on LAB1-PC01' })).toBeDisabled();
    expect(post).not.toHaveBeenCalled();
  });

  it('queues one installation for the chosen computer when ready', async () => {
    mockGet(readiness(true));
    const post = vi.spyOn(api, 'post').mockResolvedValue({ id: 'x', taskId: 't', state: 'Queued' });
    const deployed = vi.fn();
    const close = vi.fn();
    render(<DeployDialog versionId="v1" title="Install" onClose={close} onDeployed={deployed} />);
    fireEvent.click(await screen.findByRole('button', { name: /LAB1-PC01/ }));
    const install = await screen.findByRole('button', { name: 'Install on LAB1-PC01' });
    await act(async () => { fireEvent.click(install); });
    expect(post).toHaveBeenCalledWith('deployments', { versionId: 'v1', deviceId: 'd1' });
    expect(deployed).toHaveBeenCalledOnce();
    expect(close).toHaveBeenCalledOnce();
  });

  it('shows the server refusal and keeps the dialog open', async () => {
    mockGet(readiness(true));
    vi.spyOn(api, 'post').mockRejectedValue(new Error('An installation of this application is already pending for this computer.'));
    const close = vi.fn();
    render(<DeployDialog versionId="v1" title="Install" onClose={close} onDeployed={() => {}} />);
    fireEvent.click(await screen.findByRole('button', { name: /LAB1-PC01/ }));
    const install = await screen.findByRole('button', { name: 'Install on LAB1-PC01' });
    await act(async () => { fireEvent.click(install); });
    expect(await screen.findByText(/already pending/)).toBeInTheDocument();
    expect(close).not.toHaveBeenCalled();
  });
});

describe('removal', () => {
  it('checks removal readiness and sends a removal, never an installation', async () => {
    const get = mockGet(readiness(true));
    const post = vi.spyOn(api, 'post').mockResolvedValue({});
    render(<DeployDialog versionId="v1" title="Remove" action="Uninstall" onClose={() => {}} onDeployed={() => {}} />);
    fireEvent.click(await screen.findByRole('button', { name: /LAB1-PC01/ }));
    const remove = await screen.findByRole('button', { name: 'Remove from LAB1-PC01' });
    expect(get).toHaveBeenCalledWith('catalog/versions/v1/readiness?deviceId=d1&action=Uninstall');
    await act(async () => { fireEvent.click(remove); });
    expect(post).toHaveBeenCalledWith('deployments', { versionId: 'v1', deviceId: 'd1', action: 'Uninstall' });
  });
});

describe('installation history', () => {
  const row = (over: Partial<DeploymentRow>): DeploymentRow => ({
    id: 'r', deviceId: 'd1', packageVersionId: 'v1', taskId: 't', action: 'Install', rolloutId: null, createdAt: '2026-12-11T10:00:00Z', createdBy: 'admin',
    resultCode: null, resultDetail: null, completedAt: null, hostname: 'LAB1-PC01', version: '2.56', package: 'Git', state: 'Queued', progress: null, ...over,
  });

  it('distinguishes a verified install from an installer that only exited cleanly', async () => {
    vi.spyOn(api, 'get').mockResolvedValue([
      row({ id: 'a', state: 'Succeeded', resultCode: 'Installed', completedAt: '2026-12-11T10:05:00Z' }),
      row({ id: 'b', state: 'Failed', resultCode: 'VerificationFailed', resultDetail: 'Git 2.56 was not found after the installer exited with 0.' }),
      row({ id: 'c', state: 'Queued' }),
    ]);
    render(<DeploymentHistory query="versionId=v1" />);
    expect(await screen.findByText('Installed and verified')).toBeInTheDocument();
    expect(screen.getByText('Installer finished but the application was not found')).toBeInTheDocument();
    expect(screen.getByText('Waiting for computer')).toBeInTheDocument();
  });

  it('is hidden from people without management access', async () => {
    vi.spyOn(api, 'get').mockRejectedValue(new Error('Request failed (403)'));
    const { container } = render(<DeploymentHistory query="deviceId=d1" />);
    await act(async () => {});
    expect(container).toBeEmptyDOMElement();
  });
});
