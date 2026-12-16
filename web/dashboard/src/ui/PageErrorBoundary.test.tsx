import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { PageErrorBoundary } from './PageErrorBoundary';

function Broken(): never {
  // What React.lazy throws when a deploy has removed the page's old chunk.
  throw new TypeError('Failed to fetch dynamically imported module: /assets/Software-old.js');
}

afterEach(() => vi.restoreAllMocks());

describe('PageErrorBoundary', () => {
  it('replaces a page that failed to load with a reload prompt instead of a blank screen', async () => {
    vi.spyOn(console, 'error').mockImplementation(() => {});
    const reload = vi.fn();
    render(<PageErrorBoundary onReload={reload}><Broken /></PageErrorBoundary>);
    expect(screen.getByRole('alert')).toHaveTextContent('This page could not be displayed');
    expect(screen.queryByText(/Software-old/)).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Reload dashboard' }));
    expect(reload).toHaveBeenCalledOnce();
  });

  it('renders the page normally when nothing fails', () => {
    render(<PageErrorBoundary><p>Overview</p></PageErrorBoundary>);
    expect(screen.getByText('Overview')).toBeInTheDocument();
  });
});
