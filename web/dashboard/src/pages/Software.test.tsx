import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { api } from '../api';
import { Software } from './Software';

describe('Software page', () => {
  it('shows which computers have an application in a dialog', async () => {
    vi.spyOn(api, 'get').mockImplementation(async (path: string) => {
      if (path === 'software') return [{ name: 'Google Chrome', publisher: 'Google', version: '131.0', deviceCount: 2 }];
      if (path.startsWith('software/devices')) return [{ id: 'd1', hostname: 'ML1-PC01', location: 'Main Lab 1', version: '131.0' }];
      return { rows: [], hasMore: false };
    });
    render(<Software />);
    await userEvent.click(await screen.findByRole('button', { name: 'Show computers' }));
    const dialog = await screen.findByRole('dialog', { name: 'Google Chrome' });
    expect(await within(dialog).findByRole('link', { name: 'ML1-PC01' })).toHaveAttribute('href', '#/devices/d1');
    expect(within(dialog).getByText('Installed on 1 computer.')).toBeInTheDocument();
  });
});
