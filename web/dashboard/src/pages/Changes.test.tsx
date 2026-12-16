import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { api } from '../api';
import { Changes } from './Changes';

describe('change log', () => {
  it('sends search and date filters to the server and pages the results', async () => {
    const get = vi.spyOn(api, 'get').mockImplementation(async (path) => path === 'overview' ? { locations: [] } : { total: 60, rows: [{ id: 1, deviceId: 'pc', hostname: 'LAB-PC', location: 'Lab', detectedAt: new Date().toISOString(), category: 'software', changeType: 'added', subject: 'Editor', summary: 'Editor installed' }] });
    const user = userEvent.setup();
    render(<Changes />);
    await screen.findByText('Editor installed');
    await user.type(screen.getByRole('searchbox', { name: 'Search changes' }), 'Editor');
    await waitFor(() => expect(get.mock.calls.some(([path]) => path.includes('search=Editor'))).toBe(true));
    await user.selectOptions(screen.getByRole('combobox', { name: 'Change date range' }), '7');
    await waitFor(() => expect(get.mock.calls.some(([path]) => path.includes('days=7'))).toBe(true));
    await user.click(screen.getByRole('button', { name: 'Next' }));
    await waitFor(() => expect(get.mock.calls.some(([path]) => path.includes('offset=50'))).toBe(true));
  });
});
