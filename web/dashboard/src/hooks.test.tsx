import { act, renderHook, waitFor } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { api } from './api';
import { useApi } from './hooks';

describe('useApi', () => {
  it('returns data and when it arrived', async () => {
    vi.spyOn(api, 'get').mockResolvedValue({ total: 3 });
    const { result } = renderHook(() => useApi<{ total: number }>('overview'));
    expect(result.current.loading).toBe(true);
    await waitFor(() => expect(result.current.loading).toBe(false));
    expect(result.current.data).toEqual({ total: 3 });
    expect(result.current.updatedAt).toBeInstanceOf(Date);
  });

  it('ignores a slow answer for a path that is no longer shown', async () => {
    let resolveFirst: (v: unknown) => void = () => {};
    vi.spyOn(api, 'get').mockImplementation((path: string) =>
      path === 'devices?page=1' ? new Promise((r) => (resolveFirst = r)) : Promise.resolve(['second']),
    );
    const { result, rerender } = renderHook(({ path }) => useApi<string[]>(path), { initialProps: { path: 'devices?page=1' } });
    rerender({ path: 'devices?page=2' });
    await waitFor(() => expect(result.current.data).toEqual(['second']));
    await act(async () => resolveFirst(['first']));
    expect(result.current.data).toEqual(['second']);
  });

  it('keeps the last data and reports the error when a refresh fails', async () => {
    const get = vi.spyOn(api, 'get').mockResolvedValueOnce(['a']).mockRejectedValueOnce(new Error('Request failed (503)'));
    const { result } = renderHook(() => useApi<string[]>('devices'));
    await waitFor(() => expect(result.current.data).toEqual(['a']));
    act(() => result.current.reload());
    await waitFor(() => expect(result.current.error).toBe('Request failed (503)'));
    expect(result.current.data).toEqual(['a']);
    expect(get).toHaveBeenCalledTimes(2);
  });
});
