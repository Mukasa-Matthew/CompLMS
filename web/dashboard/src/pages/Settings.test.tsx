import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { api } from '../api';
import { axeViolations } from '../test/axe';
import { Settings } from './Settings';

describe('Settings', () => {
  it('creates an enrollment code and shows it once', async () => {
    vi.spyOn(api, 'get').mockResolvedValue([]);
    const post = vi.spyOn(api, 'post').mockResolvedValue({ code: 'LM-SECRET-CODE-1234' });
    render(<Settings username="admin" tab="enrollment" />);

    await userEvent.click((await screen.findAllByRole('button', { name: 'Create code' }))[0]!);
    const dialog = await screen.findByRole('dialog', { name: 'Create an enrollment code' });
    await userEvent.type(within(dialog).getByLabelText('Lab name'), 'Main Lab 1');
    await userEvent.type(within(dialog).getByLabelText('Number of computers'), '40');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Create code' }));

    expect(post).toHaveBeenCalledWith('enrollment-codes', { label: 'Main Lab 1', expiresInDays: 7, maxUses: 40 });
    expect(await screen.findByRole('dialog', { name: 'Copy the new code' })).toHaveTextContent('LM-SECRET-CODE-1234');
  });

  it('lists active codes plainly and keeps old ones out of the way', async () => {
    const base = { createdAt: '2026-12-10T12:23:00Z', createdBy: 'admin', lastUsedAt: null, revokedAt: null };
    vi.spyOn(api, 'get').mockResolvedValue([
      { ...base, id: 'c1', label: 'TEST 1', hint: 'YUTK', expiresAt: '2099-12-10T00:00:00Z', useCount: 1, maxUses: null, active: true },
      { ...base, id: 'c2', label: 'Main Lab', hint: 'ABCD', expiresAt: '2099-12-10T00:00:00Z', useCount: 12, maxUses: 40, active: true },
      { ...base, id: 'c3', label: 'Old Lab', hint: 'ZZZZ', expiresAt: null, useCount: 3, maxUses: null, active: false, revokedAt: '2026-12-12T00:00:00Z' },
    ]);
    const { container } = render(<Settings username="admin" tab="enrollment" />);
    const table = await screen.findByRole('region', { name: 'Active enrollment codes table' });
    expect(within(table).getByText('1 enrolled')).toBeInTheDocument();
    expect(within(table).getByText('No limit')).toBeInTheDocument();
    expect(within(table).getByRole('meter', { name: 'Computers enrolled with the Main Lab code' })).toHaveAttribute('aria-valuenow', '12');
    expect(within(table).queryByText('Old Lab')).toBeNull();
    expect(screen.getByText('Show 1 expired or revoked code')).toBeInTheDocument();
    expect(screen.queryByText(/any number/)).toBeNull();
    expect(await axeViolations(container)).toEqual([]);
  });

  it('lets an administrator remove others but not themselves', async () => {
    vi.spyOn(api, 'get').mockResolvedValue([
      { id: 'u1', username: 'admin', createdAt: '2026-12-01T00:00:00Z', lastLoginAt: null },
      { id: 'u2', username: 'grace', createdAt: '2026-12-01T00:00:00Z', lastLoginAt: null },
    ]);
    const del = vi.spyOn(api, 'del').mockResolvedValue(undefined);
    const { container } = render(<Settings username="admin" tab="administrators" />);

    const rows = await screen.findAllByRole('row');
    expect(within(rows[1]!).queryByRole('button', { name: 'Remove' })).toBeNull();
    await userEvent.click(within(rows[2]!).getByRole('button', { name: 'Remove' }));
    await userEvent.click(screen.getByRole('button', { name: 'Remove administrator' }));
    expect(del).toHaveBeenCalledWith('users/u2');
    expect(await axeViolations(container)).toEqual([]);
  });

  it('adds an administrator only when both passwords match', async () => {
    vi.spyOn(api, 'get').mockResolvedValue([]);
    const post = vi.spyOn(api, 'post').mockResolvedValue({ username: 'grace' });
    render(<Settings username="admin" tab="administrators" />);
    await userEvent.click(await screen.findByRole('button', { name: 'Add administrator' }));
    const dialog = await screen.findByRole('dialog');
    await userEvent.type(within(dialog).getByLabelText('Username'), 'grace');
    await userEvent.type(within(dialog).getByLabelText('Password'), 'long-enough-pass-1');
    await userEvent.type(within(dialog).getByLabelText('Repeat password'), 'long-enough-pass-2');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Add administrator' }));
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('The passwords do not match.');
    expect(post).not.toHaveBeenCalled();

    await userEvent.clear(within(dialog).getByLabelText('Repeat password'));
    await userEvent.type(within(dialog).getByLabelText('Repeat password'), 'long-enough-pass-1');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Add administrator' }));
    expect(post).toHaveBeenCalledWith('users', { username: 'grace', password: 'long-enough-pass-1' });
  });

  it('changes your password and shows the server message when it is refused', async () => {
    vi.spyOn(api, 'get').mockResolvedValue([]);
    const post = vi.spyOn(api, 'post').mockRejectedValue(new Error('Current password is incorrect.'));
    render(<Settings username="admin" tab="account" />);
    await userEvent.type(screen.getByLabelText('Current password'), 'wrong-password-1');
    await userEvent.type(screen.getByLabelText('New password'), 'brand-new-pass-123');
    await userEvent.type(screen.getByLabelText('Repeat new password'), 'brand-new-pass-123');
    await userEvent.click(screen.getByRole('button', { name: 'Change password' }));
    expect(post).toHaveBeenCalledWith('auth/change-password', { currentPassword: 'wrong-password-1', newPassword: 'brand-new-pass-123' });
    expect(await screen.findByRole('alert')).toHaveTextContent('Current password is incorrect.');
  });

  it('marks the open section', () => {
    vi.spyOn(api, 'get').mockResolvedValue([]);
    render(<Settings username="admin" tab="audit" />);
    expect(screen.getByRole('link', { name: 'Audit log' })).toHaveAttribute('aria-current', 'page');
  });
});
