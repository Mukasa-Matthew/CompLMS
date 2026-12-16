import { act, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { api } from '../api';
import { RolloutDialog, RolloutsPanel, type RolloutSummary } from './Rollouts';

afterEach(() => vi.restoreAllMocks());

const labs = [{ lab: 'Lab 1', computers: 30 }];

describe('rollout dialog', () => {
  it('needs the computer count typed before starting, and sends the staging settings', async () => {
    vi.spyOn(api, 'get').mockResolvedValue(labs as never);
    const post = vi.spyOn(api, 'post').mockResolvedValue({ id: 'r1', state: 'Canary' });
    const created = vi.fn();
    render(<RolloutDialog versionId="v1" title="Install on several" onClose={() => {}} onCreated={created} />);
    fireEvent.change(await screen.findByLabelText('Lab'), { target: { value: 'Lab 1' } });
    const start = screen.getByRole('button', { name: 'Start rollout' });
    expect(start).toBeDisabled();
    fireEvent.change(screen.getByLabelText('Type 30 to confirm the number of computers'), { target: { value: '30' } });
    expect(start).toBeEnabled();
    await act(async () => { fireEvent.click(start); });
    expect(post).toHaveBeenCalledWith('rollouts', { versionId: 'v1', action: 'Install', lab: 'Lab 1', canarySize: 2, maxConcurrent: 5, maxFailures: 2, confirmCount: 30 });
    expect(created).toHaveBeenCalledOnce();
  });

  it('shows why the server refused', async () => {
    vi.spyOn(api, 'get').mockResolvedValue(labs as never);
    vi.spyOn(api, 'post').mockRejectedValue(new Error('Software installation is awaiting Windows verification and is not enabled on this server.'));
    render(<RolloutDialog versionId="v1" title="Install on several" onClose={() => {}} onCreated={() => {}} />);
    fireEvent.change(await screen.findByLabelText('Lab'), { target: { value: 'Lab 1' } });
    fireEvent.change(screen.getByLabelText('Type 30 to confirm the number of computers'), { target: { value: '30' } });
    await act(async () => { fireEvent.click(screen.getByRole('button', { name: 'Start rollout' })); });
    expect(await screen.findByText(/awaiting Windows verification/)).toBeInTheDocument();
  });
});

describe('rollouts panel', () => {
  const rollout = (over: Partial<RolloutSummary>): RolloutSummary => ({
    id: 'r1', packageVersionId: 'v1', action: 'Install', createdAt: '2026-12-16T10:00:00Z', createdBy: 'admin', lab: 'Lab 1', targetCount: 30, canarySize: 2,
    maxConcurrent: 5, maxFailures: 2, state: 'AwaitingApproval', stateReason: 'The first group finished. Check the results, then continue.', completedAt: null, version: '2.56',
    counts: [{ state: 'Succeeded', count: 2 }, { state: 'Pending', count: 28 }], ...over,
  });

  it('asks before continuing past the first group', async () => {
    vi.spyOn(api, 'get').mockResolvedValue([rollout({})] as never);
    const post = vi.spyOn(api, 'post').mockResolvedValue({});
    render(<RolloutsPanel versionId="v1" />);
    const table = await screen.findByRole('region', { name: 'Rollouts table' });
    expect(within(table).getByText('Waiting for you to continue')).toBeInTheDocument();
    expect(within(table).getByText('2 succeeded · 28 waiting')).toBeInTheDocument();
    fireEvent.click(within(table).getByRole('button', { name: 'Continue' }));
    const dialog = await screen.findByRole('alertdialog');
    await act(async () => { fireEvent.click(within(dialog).getByRole('button', { name: 'Continue' })); });
    expect(post).toHaveBeenCalledWith('rollouts/r1/continue');
  });

  it('offers no actions on a finished rollout', async () => {
    vi.spyOn(api, 'get').mockResolvedValue([rollout({ state: 'Completed', stateReason: null })] as never);
    render(<RolloutsPanel versionId="v1" />);
    const table = await screen.findByRole('region', { name: 'Rollouts table' });
    expect(within(table).queryByRole('button', { name: 'Continue' })).not.toBeInTheDocument();
    expect(within(table).queryByRole('button', { name: 'Cancel' })).not.toBeInTheDocument();
    expect(within(table).queryByRole('button', { name: 'Pause' })).not.toBeInTheDocument();
  });
});
