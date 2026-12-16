import { fireEvent, render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { SoftwareIcon } from './InventoryIcons';

describe('software icon', () => {
  it('uses a local file and falls back when the file fails to load', () => {
    const { container } = render(<SoftwareIcon name="Google Chrome" publisher="Google" />);
    const image = container.querySelector('img');
    expect(image).toHaveAttribute('src', '/icons/software/googlechrome.svg');
    fireEvent.error(image!);
    expect(container.querySelector('img')).toBeNull();
    expect(container.querySelector('svg')).toBeInTheDocument();
    expect(screen.queryByRole('img')).toBeNull();
  });
});
