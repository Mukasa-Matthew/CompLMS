import type { ReactNode } from 'react';
import { link } from '../router';

const icons: Record<string, ReactNode> = {
  overview: <path d="M3 13h8V3H3v10zm0 8h8v-6H3v6zm10 0h8V11h-8v10zm0-18v6h8V3h-8z" />,
  devices: <path d="M4 5h16a1 1 0 0 1 1 1v10a1 1 0 0 1-1 1h-6v2h3v2H7v-2h3v-2H4a1 1 0 0 1-1-1V6a1 1 0 0 1 1-1zm1 2v8h14V7H5z" />,
  changes: <path d="M13 3a9 9 0 0 0-9 9H1l4 4 4-4H6a7 7 0 1 1 2.05 4.95l-1.42 1.42A9 9 0 1 0 13 3zm-1 5v5l4.25 2.52.77-1.28-3.52-2.09V8H12z" />,
  software: <path d="M4 4h7v7H4V4zm9 0h7v7h-7V4zM4 13h7v7H4v-7zm12.5 0 3.5 3.5-3.5 3.5-3.5-3.5 3.5-3.5z" />,
  settings: (
    <path d="M19.4 13a7.6 7.6 0 0 0 0-2l2.1-1.6-2-3.5-2.5 1a7.4 7.4 0 0 0-1.7-1L15 3.3h-4l-.4 2.6a7.4 7.4 0 0 0-1.7 1l-2.5-1-2 3.5L6.6 11a7.6 7.6 0 0 0 0 2l-2.1 1.6 2 3.5 2.5-1a7.4 7.4 0 0 0 1.7 1l.4 2.6h4l.4-2.6a7.4 7.4 0 0 0 1.7-1l2.5 1 2-3.5L19.4 13zM13 15.5a3.5 3.5 0 1 1 0-7 3.5 3.5 0 0 1 0 7z" />
  ),
};

const items: [string, string][] = [
  ['overview', 'Overview'],
  ['devices', 'Computers'],
  ['changes', 'Changes'],
  ['software', 'Software'],
  ['settings', 'Settings'],
];

export function Layout({ section, username, onLogout, children }: { section: string; username: string; onLogout: () => void; children: ReactNode }) {
  return (
    <div className="shell">
      <aside className="sidebar">
        <div className="brand">
          <img src="/favicon.svg" alt="" />
          LabMonitor
        </div>
        <nav className="nav">
          {items.map(([key, label]) => (
            <a key={key} href={link(key)} className={section === key ? 'active' : ''}>
              <svg viewBox="0 0 24 24" fill="currentColor" aria-hidden="true">
                {icons[key]}
              </svg>
              {label}
            </a>
          ))}
        </nav>
        <div className="sidebar-footer">
          <div className="user" title={username}>
            {username}
          </div>
          <button className="link" onClick={onLogout}>
            Sign out
          </button>
        </div>
      </aside>
      <main className="main">{children}</main>
    </div>
  );
}
