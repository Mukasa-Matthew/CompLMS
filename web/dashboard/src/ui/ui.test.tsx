import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { axeViolations } from '../test/axe';
import { Button } from './Button';
import { ConfirmDialog } from './Dialog';
import { Field, Input } from './Field';
import { StatusBadge } from './Status';

describe('StatusBadge', () => {
  it.each([
    ['online', 'Online'],
    ['degraded', 'Needs attention'],
    ['offline', 'Offline'],
    ['blocked', 'Blocked'],
  ])('shows a word, not only a colour, for %s', async (status, label) => {
    const { container } = render(<StatusBadge status={status} />);
    expect(screen.getByText(label)).toBeInTheDocument();
    expect(container.querySelector('svg')).toHaveAttribute('aria-hidden', 'true');
    expect(await axeViolations(container)).toEqual([]);
  });
});

describe('Field', () => {
  it('labels its control and announces the hint with it', () => {
    render(<Field label="Lab name" hint="For example, Lab 1.">{(p) => <Input {...p} />}</Field>);
    expect(screen.getByLabelText('Lab name')).toHaveAccessibleDescription('For example, Lab 1.');
  });
});

describe('ConfirmDialog', () => {
  const renderDialog = (onConfirm: () => Promise<unknown>) =>
    render(<ConfirmDialog trigger={<Button>Delete</Button>} title="Delete PC-01?" description="This removes its history." confirmLabel="Delete computer" tone="danger" onConfirm={onConfirm} />);

  it('runs the action only after confirming, then closes', async () => {
    const onConfirm = vi.fn().mockResolvedValue(undefined);
    renderDialog(onConfirm);

    await userEvent.click(screen.getByRole('button', { name: 'Delete' }));
    expect(screen.getByRole('alertdialog', { name: 'Delete PC-01?' })).toBeInTheDocument();
    expect(onConfirm).not.toHaveBeenCalled();

    await userEvent.click(screen.getByRole('button', { name: 'Delete computer' }));
    expect(onConfirm).toHaveBeenCalledOnce();
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
  });

  it('stays open and shows the message when the action fails', async () => {
    renderDialog(() => Promise.reject(new Error('Server said no.')));

    await userEvent.click(screen.getByRole('button', { name: 'Delete' }));
    await userEvent.click(screen.getByRole('button', { name: 'Delete computer' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('Server said no.');
    expect(screen.getByRole('alertdialog')).toBeInTheDocument();
  });

  it('does nothing when cancelled', async () => {
    const onConfirm = vi.fn();
    renderDialog(onConfirm);
    await userEvent.click(screen.getByRole('button', { name: 'Delete' }));
    await userEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(onConfirm).not.toHaveBeenCalled();
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
  });
});
