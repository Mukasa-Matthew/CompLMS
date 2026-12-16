import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { api } from '../api';
import { GlobalSearch } from './GlobalSearch';

describe('global search', () => {
  afterEach(() => vi.restoreAllMocks());
  it('debounces a query and supports keyboard navigation to a result', async () => {
    const get = vi.spyOn(api, 'get').mockResolvedValue({ computers: [{ id: 'pc1', hostname: 'LAB-PC', location: 'Lab A', primaryIpAddress: '10.0.0.1', osName: 'Windows' }], labs: [], software: [], changes: [] });
    const user = userEvent.setup();
    render(<GlobalSearch />);
    const input = screen.getByRole('combobox', { name: 'Global search' });
    await user.type(input, 'LAB');
    expect(await screen.findByRole('option', { name: /LAB-PC/ })).toBeInTheDocument();
    expect(get).toHaveBeenCalledWith('search?q=LAB');
    await user.keyboard('{ArrowDown}{Enter}');
    expect(window.location.hash).toBe('#/devices/pc1');
  });
});
