import { act, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { api } from '../api';
import { LicencesPanel, parseSeats, type LicenceUse } from './Licences';

afterEach(() => vi.restoreAllMocks());

describe('parseSeats', () => {
  it('treats empty as not counted and accepts whole numbers in range', () => {
    expect(parseSeats('  ')).toEqual({ seats: null });
    expect(parseSeats('50')).toEqual({ seats: 50 });
    expect(parseSeats('0')).toHaveProperty('error');
    expect(parseSeats('2.5')).toHaveProperty('error');
    expect(parseSeats('-3')).toHaveProperty('error');
    expect(parseSeats('100001')).toHaveProperty('error');
  });
});

describe('licences panel', () => {
  const use = (over: Partial<LicenceUse>): LicenceUse => ({ seats: null, used: 0, computers: [], ...over });

  it('says nothing is counted for free applications', async () => {
    vi.spyOn(api, 'get').mockResolvedValue(use({}) as never);
    render(<LicencesPanel packageId="p1" archived={false} />);
    expect(await screen.findByText(/Not counted/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Count licences' })).toBeInTheDocument();
  });

  it('shows usage, the computers using a licence, and when all are in use', async () => {
    vi.spyOn(api, 'get').mockResolvedValue(use({
      seats: 2, used: 2,
      computers: [{ deviceId: 'd1', hostname: 'LAB1-PC01', application: 'Adobe Photoshop 26.0', pending: false }, { deviceId: 'd2', hostname: 'LAB1-PC02', application: null, pending: true }],
    }) as never);
    render(<LicencesPanel packageId="p1" archived={false} />);
    expect(await screen.findByRole('meter', { name: 'Licences in use' })).toHaveAttribute('aria-valuenow', '2');
    const list = screen.getByRole('list', { name: 'Computers using a licence' });
    expect(within(list).getByText('Adobe Photoshop 26.0')).toBeInTheDocument();
    expect(within(list).getByText('Installing')).toBeInTheDocument();
    expect(screen.getByText(/All licences are in use/)).toBeInTheDocument();
  });

  it('saves a number, and empty stops counting', async () => {
    vi.spyOn(api, 'get').mockResolvedValue(use({ seats: 10, used: 3 }) as never);
    const put = vi.spyOn(api, 'put').mockResolvedValue(undefined as never);
    render(<LicencesPanel packageId="p1" archived={false} />);
    fireEvent.click(await screen.findByRole('button', { name: 'Change' }));
    const field = screen.getByLabelText('Number of licences');
    fireEvent.change(field, { target: { value: '2' } });
    expect(screen.getByText(/3 computers already have it/)).toBeInTheDocument();
    fireEvent.change(field, { target: { value: 'abc' } });
    expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();
    fireEvent.change(field, { target: { value: '' } });
    await act(async () => { fireEvent.click(screen.getByRole('button', { name: 'Save' })); });
    expect(put).toHaveBeenCalledWith('catalog/packages/p1/licences', { seats: null });
  });

  it('offers no change on an archived package and hides itself without permission', async () => {
    vi.spyOn(api, 'get').mockResolvedValue(use({ seats: 5, used: 1 }) as never);
    const { unmount } = render(<LicencesPanel packageId="p1" archived />);
    expect(await screen.findByText(/licences in use/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Change' })).not.toBeInTheDocument();
    unmount();
    vi.spyOn(api, 'get').mockRejectedValue(new Error('Request failed (403)'));
    const { container } = render(<LicencesPanel packageId="p1" archived={false} />);
    await act(async () => {});
    expect(container).toBeEmptyDOMElement();
  });
});
