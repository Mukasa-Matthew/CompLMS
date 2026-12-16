import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { api, ApiError } from '../api';
import { Login } from '../pages/Login';
import { axeViolations } from '../test/axe';
import { AppShell } from './AppShell';

describe('AppShell', () => {
  it('marks the current section, offers a skip link and shows the university branding', async () => {
    const { container } = render(
      <AppShell section="devices" title="Computers" username="admin" onLogout={() => {}}>
        <h1>Computers</h1>
      </AppShell>,
    );
    const nav = screen.getByRole('navigation', { name: 'Main' });
    expect(nav.querySelector('[aria-current="page"]')).toHaveTextContent('Computers');
    expect(screen.getByRole('link', { name: 'Skip to main content' })).toBeInTheDocument();
    expect(screen.getAllByText('LabMonitor').length).toBeGreaterThan(0);
    expect(screen.getByRole('img', { name: 'Uganda Christian University crest' })).toBeInTheDocument();
    expect(document.title).toBe('Computers – LabMonitor');
    expect(await axeViolations(container)).toEqual([]);
  });
});

describe('Login', () => {
  it('says the credentials are wrong on 401 and clears the password', async () => {
    vi.spyOn(api, 'post').mockRejectedValue(new ApiError(401, 'Unauthorized'));
    render(<Login onLogin={() => {}} />);
    await userEvent.type(screen.getByLabelText('Username'), 'admin');
    await userEvent.type(screen.getByLabelText('Password'), 'nope-nope-nope');
    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Wrong username or password.');
    expect(screen.getByLabelText('Password')).toHaveValue('');
  });

  it('signs in and reports the username', async () => {
    vi.spyOn(api, 'post').mockResolvedValue({ username: 'admin' });
    const onLogin = vi.fn();
    const { container } = render(<Login onLogin={onLogin} />);
    expect(await axeViolations(container)).toEqual([]);
    await userEvent.type(screen.getByLabelText('Username'), 'admin');
    await userEvent.type(screen.getByLabelText('Password'), 'correct-horse-battery');
    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }));
    expect(onLogin).toHaveBeenCalledWith('admin');
  });
});
