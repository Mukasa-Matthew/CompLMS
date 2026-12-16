import { act, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { api } from '../api';
import { operations } from './management';
import { OperationDialog, OperationsMenu } from './OperationDialog';

afterEach(() => vi.restoreAllMocks());

const status = (enabled: string[]) => ({
  executionEnabled: true, dispatchConfigured: true, status: 'Active', generation: 'g', recoveryRequired: false, recoveryStartedAt: null, activatedAt: null,
  activeKeyId: 'k', activeKeyUsable: true, blockers: [], enabledTaskTypes: ['RefreshInventory', ...enabled], privilegedExecutionEnabled: enabled.length > 0,
});
const restart = operations.find((o) => o.key === 'RestartDevice')!;

describe('remote operations', () => {
  it('lists operations awaiting Windows verification as unavailable', async () => {
    vi.spyOn(api, 'get').mockResolvedValue(status(['LockWorkstation']));
    render(<OperationsMenu scope={{ kind: 'devices', deviceIds: ['d1'], description: 'LAB1-PC01' }} />);
    const restartOption = await screen.findByRole('option', { name: /Restart \(awaiting Windows verification\)/ });
    expect((restartOption as HTMLOptionElement).disabled).toBe(true);
    expect((screen.getByRole('option', { name: 'Lock' }) as HTMLOptionElement).disabled).toBe(false);
  });

  it('is hidden for administrators without a management role', async () => {
    vi.spyOn(api, 'get').mockRejectedValue(new Error('Forbidden'));
    const { container } = render(<OperationsMenu scope={{ kind: 'devices', deviceIds: ['d1'], description: 'LAB1-PC01' }} />);
    await act(async () => {});
    expect(container).toBeEmptyDOMElement();
  });

  it('requires the computer count to be typed and protects signed-in users by default', async () => {
    const post = vi.spyOn(api, 'post').mockResolvedValue({
      batchId: 'b1', operation: 'RestartDevice',
      targets: [
        { deviceId: 'd1', hostname: 'LAB1-PC01', status: 'Queued', taskId: 't1', reason: null },
        { deviceId: 'd2', hostname: 'LAB1-PC02', status: 'Skipped', taskId: null, reason: "The computer's agent does not allow this operation." },
      ],
    });
    render(<OperationDialog operation={restart} scope={{ kind: 'lab', lab: 'Lab 1', count: 2 }} onClose={() => {}} />);
    const submit = screen.getByRole('button', { name: 'Restart' });
    expect(submit).toBeDisabled();
    expect(screen.getByLabelText('If someone is signed in')).toHaveValue('Skip');
    fireEvent.change(screen.getByLabelText('Type 2 to confirm the number of computers'), { target: { value: '2' } });
    fireEvent.change(screen.getByLabelText(/Warning time/), { target: { value: '120' } });
    await act(async () => { fireEvent.click(submit); });
    expect(post).toHaveBeenCalledWith('management/operations', expect.objectContaining({
      operation: 'RestartDevice', lab: 'Lab 1', delaySeconds: 120, whenUserActive: 'Skip', confirmCount: 2,
    }));
    expect(screen.getByText('LAB1-PC02')).toBeInTheDocument();
    expect(screen.getByText("The computer's agent does not allow this operation.")).toBeInTheDocument();
  });

  it('shows the server refusal', async () => {
    vi.spyOn(api, 'post').mockRejectedValue(new Error('This operation is awaiting Windows verification and is not enabled on this server.'));
    render(<OperationDialog operation={restart} scope={{ kind: 'devices', deviceIds: ['d1'], description: 'LAB1-PC01' }} onClose={() => {}} />);
    fireEvent.change(screen.getByLabelText('Type 1 to confirm the number of computers'), { target: { value: '1' } });
    await act(async () => { fireEvent.click(screen.getByRole('button', { name: 'Restart' })); });
    expect(screen.getByText(/awaiting Windows verification/)).toBeInTheDocument();
  });
});
