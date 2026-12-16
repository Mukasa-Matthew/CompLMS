import { AppWindow, ChevronsUpDown, History, KeyRound, LayoutDashboard, LogOut, Menu, Monitor, Settings, X } from 'lucide-react';
import { Dialog as RadixDialog, DropdownMenu } from 'radix-ui';
import { useEffect, useState, type ReactNode } from 'react';
import { cn } from '../lib/cn';
import { link } from '../router';
import { Brand } from './Brand';
import { GlobalSearch } from './GlobalSearch';
import { NotificationCentre } from './NotificationCentre';

export const navItems = [
  { key: 'overview', label: 'Overview', icon: LayoutDashboard },
  { key: 'devices', label: 'Computers', icon: Monitor },
  { key: 'changes', label: 'Changes', icon: History },
  { key: 'software', label: 'Software', icon: AppWindow },
  { key: 'settings', label: 'Settings', icon: Settings },
] as const;

function Nav({ section, onNavigate }: { section: string; onNavigate?: () => void }) {
  return (
    <nav aria-label="Main" className="grid gap-1.5 px-4">
      {navItems.map(({ key, label, icon: Icon }) => {
        const active = section === key;
        return (
          <a
            key={key}
            href={link(key)}
            onClick={onNavigate}
            aria-current={active ? 'page' : undefined}
            className={cn(
              'relative flex h-11 items-center gap-3 rounded-md px-3.5 text-sm font-medium no-underline transition-colors focus-visible:outline-white',
              active ? 'bg-white font-semibold text-sidebar-active shadow-sm before:absolute before:inset-y-2.5 before:left-0 before:w-1 before:rounded-full before:bg-sidebar-avatar' : 'text-sidebar-muted hover:bg-white/10 hover:text-white',
            )}
          >
            <Icon className="size-5 shrink-0" aria-hidden="true" />
            {label}
          </a>
        );
      })}
    </nav>
  );
}

function UserMenu({ username, onLogout, header = false }: { username: string; onLogout: () => void; header?: boolean }) {
  const item = 'flex h-9 cursor-pointer items-center gap-2.5 rounded-sm px-2.5 text-sm text-ink outline-none data-[highlighted]:bg-subtle';
  return (
    <DropdownMenu.Root>
      <DropdownMenu.Trigger aria-label={header ? `Account menu for ${username}` : undefined} className={header ? 'grid size-10 place-items-center rounded-full bg-sidebar-avatar text-sm text-white hover:bg-sidebar-active' : 'flex w-full items-center gap-2.5 rounded-md px-3 py-2 text-left text-sm text-white hover:bg-white/10 focus-visible:outline-white'}>
        <span aria-hidden="true" className={header ? 'font-semibold uppercase' : 'grid size-9 shrink-0 place-items-center rounded-full bg-sidebar-avatar text-xs font-semibold uppercase'}>
          {username.slice(0, 1)}
        </span>
        {!header && <span className="min-w-0 flex-1">
          <span className="block truncate font-medium">{username}</span>
          <span className="block text-xs text-sidebar-muted">Administrator</span>
        </span>}
        {!header && <ChevronsUpDown className="size-4 text-sidebar-muted" aria-hidden="true" />}
        <span className="sr-only">Account menu</span>
      </DropdownMenu.Trigger>
      <DropdownMenu.Portal>
        <DropdownMenu.Content side={header ? 'bottom' : 'top'} align={header ? 'end' : 'start'} sideOffset={6} className="z-50 min-w-52 rounded-md border border-line bg-surface p-1 shadow-[0_8px_24px_-8px_rgb(16_36_61/0.3)]">
          {header && <div className="border-b border-line px-2.5 py-2"><p className="text-sm font-semibold text-ink">{username}</p><p className="text-xs text-muted">Administrator</p></div>}
          <DropdownMenu.Item className={item} onSelect={() => (window.location.hash = link('settings', 'account'))}>
            <KeyRound className="size-4 text-muted" aria-hidden="true" />
            Change password
          </DropdownMenu.Item>
          <DropdownMenu.Separator className="my-1 h-px bg-line" />
          <DropdownMenu.Item className={item} onSelect={onLogout}>
            <LogOut className="size-4 text-muted" aria-hidden="true" />
            Sign out
          </DropdownMenu.Item>
        </DropdownMenu.Content>
      </DropdownMenu.Portal>
    </DropdownMenu.Root>
  );
}

function SidebarContent({ section, username, onLogout, onNavigate }: { section: string; username: string; onLogout: () => void; onNavigate?: () => void }) {
  return (
    <div className="sidebar-surface flex h-full flex-col py-6">
      <Brand className="px-7" />
      <div aria-hidden="true" className="mx-7 mt-6 flex h-1 overflow-hidden rounded-full"><span className="w-2/5 bg-white/30" /><span className="w-1/5 bg-brand-red" /><span className="w-1/5 bg-brand-yellow" /><span className="w-1/5 bg-brand-green" /></div>
      <p className="px-7 pt-8 pb-3 text-[0.65rem] font-semibold tracking-[0.14em] text-sidebar-muted">WORKSPACE</p>
      <Nav section={section} onNavigate={onNavigate} />
      <div className="mt-auto border-t border-white/15 px-4 pt-4">
        <UserMenu username={username} onLogout={onLogout} />
      </div>
    </div>
  );
}

export function AppShell({ section, title, username, onLogout, children }: { section: string; title: string; username: string; onLogout: () => void; children: ReactNode }) {
  const [menuOpen, setMenuOpen] = useState(false);

  useEffect(() => {
    document.title = `${title} – LabMonitor`;
  }, [title]);

  return (
    <div className="min-h-dvh lg:grid lg:h-dvh lg:grid-cols-[16rem_1fr] lg:overflow-hidden">
      <a href="#main" onClick={(e) => { e.preventDefault(); document.getElementById('main')?.focus(); }} className="sr-only z-50 rounded-md bg-surface px-3 py-2 text-sm font-medium focus:not-sr-only focus:fixed focus:top-3 focus:left-3">
        Skip to main content
      </a>

      <aside className="sticky top-0 hidden h-dvh lg:block">
        <SidebarContent section={section} username={username} onLogout={onLogout} />
      </aside>

      {/* Small screens: a top bar with a menu button that opens the same navigation as a sheet. */}
      <div className="sticky top-0 z-30 flex h-14 items-center gap-3 bg-sidebar-start px-4 lg:hidden">
        <RadixDialog.Root open={menuOpen} onOpenChange={setMenuOpen}>
          <RadixDialog.Trigger className="grid size-9 place-items-center rounded-md text-white hover:bg-white/10 focus-visible:outline-white" aria-label="Open menu">
            <Menu className="size-5" aria-hidden="true" />
          </RadixDialog.Trigger>
          <RadixDialog.Portal>
            <RadixDialog.Overlay className="fixed inset-0 z-40 bg-navy/50" />
            <RadixDialog.Content className="fixed inset-y-0 left-0 z-50 w-72 max-w-[85vw]">
              <RadixDialog.Title className="sr-only">Menu</RadixDialog.Title>
              <RadixDialog.Description className="sr-only">Main navigation</RadixDialog.Description>
              <SidebarContent section={section} username={username} onLogout={onLogout} onNavigate={() => setMenuOpen(false)} />
              <RadixDialog.Close className="absolute top-4 right-3 grid size-9 place-items-center rounded-md text-white hover:bg-white/10 focus-visible:outline-white" aria-label="Close menu">
                <X className="size-5" aria-hidden="true" />
              </RadixDialog.Close>
            </RadixDialog.Content>
          </RadixDialog.Portal>
        </RadixDialog.Root>
        <span className="font-semibold text-white">LabMonitor</span>
      </div>

      <div className="min-w-0 lg:overflow-y-auto"><header className="sticky top-14 z-20 flex h-16 items-center justify-between gap-3 border-b border-line bg-surface px-4 sm:px-6 lg:top-0"><div className="flex min-w-0 items-center gap-3"><span className="hidden size-10 shrink-0 place-items-center rounded-lg bg-primary-soft text-primary sm:grid"><Monitor className="size-5" aria-hidden="true" /></span><div className="min-w-0"><p className="truncate text-xs font-medium text-muted">ICT Infrastructure Management</p><p className="truncate text-sm font-semibold text-ink">{title}</p></div></div><div className="flex shrink-0 items-center gap-2 sm:gap-3"><GlobalSearch /><NotificationCentre username={username} /><UserMenu username={username} onLogout={onLogout} header /></div></header>
      <main id="main" tabIndex={-1} className="min-w-0 p-5 outline-none sm:p-6">
        <div className="w-full">{children}</div>
      </main></div>
    </div>
  );
}
