import { ChevronsUpDown, History, KeyRound, LayoutDashboard, LogOut, Menu, Monitor, Package, Settings as SettingsIcon, X } from 'lucide-react';
import { Dialog as RadixDialog, DropdownMenu } from 'radix-ui';
import { useEffect, useState, type ReactNode } from 'react';
import { cn } from '../lib/cn';
import { link } from '../router';
import { Brand } from './Brand';

export const navItems = [
  { key: 'overview', label: 'Overview', icon: LayoutDashboard },
  { key: 'devices', label: 'Computers', icon: Monitor },
  { key: 'changes', label: 'Changes', icon: History },
  { key: 'software', label: 'Software', icon: Package },
  { key: 'settings', label: 'Settings', icon: SettingsIcon },
] as const;

function Nav({ section, onNavigate }: { section: string; onNavigate?: () => void }) {
  return (
    <nav aria-label="Main" className="grid gap-0.5 px-3">
      {navItems.map(({ key, label, icon: Icon }) => {
        const active = section === key;
        return (
          <a
            key={key}
            href={link(key)}
            onClick={onNavigate}
            aria-current={active ? 'page' : undefined}
            className={cn(
              'relative flex h-9 items-center gap-3 rounded-md px-3 text-sm font-medium text-navy-ink no-underline transition-colors hover:bg-navy-raised hover:text-white focus-visible:outline-white',
              active && 'bg-navy-raised text-white before:absolute before:inset-y-2 before:left-0 before:w-[3px] before:rounded-full before:bg-primary',
            )}
          >
            <Icon className="size-[18px]" aria-hidden="true" />
            {label}
          </a>
        );
      })}
    </nav>
  );
}

function UserMenu({ username, onLogout }: { username: string; onLogout: () => void }) {
  const item = 'flex h-9 cursor-pointer items-center gap-2.5 rounded-sm px-2.5 text-sm text-ink outline-none data-[highlighted]:bg-subtle';
  return (
    <DropdownMenu.Root>
      <DropdownMenu.Trigger className="flex w-full items-center gap-2.5 rounded-md px-3 py-2 text-left text-sm text-white hover:bg-navy-raised focus-visible:outline-white">
        <span aria-hidden="true" className="grid size-7 shrink-0 place-items-center rounded-full bg-navy-line text-xs font-semibold uppercase">
          {username.slice(0, 1)}
        </span>
        <span className="min-w-0 flex-1">
          <span className="block truncate font-medium">{username}</span>
          <span className="block text-xs text-navy-ink">Administrator</span>
        </span>
        <ChevronsUpDown className="size-4 text-navy-ink" aria-hidden="true" />
        <span className="sr-only">Account menu</span>
      </DropdownMenu.Trigger>
      <DropdownMenu.Portal>
        <DropdownMenu.Content side="top" align="start" sideOffset={6} className="z-50 min-w-52 rounded-md border border-line bg-surface p-1 shadow-[0_8px_24px_-8px_rgb(16_36_61/0.3)]">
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
    <div className="flex h-full flex-col gap-6 bg-navy py-5">
      <Brand className="px-6" />
      <Nav section={section} onNavigate={onNavigate} />
      <div className="mt-auto border-t border-navy-line px-3 pt-3">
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
    <div className="min-h-dvh lg:grid lg:grid-cols-[15rem_1fr]">
      <a href="#main" onClick={(e) => { e.preventDefault(); document.getElementById('main')?.focus(); }} className="sr-only z-50 rounded-md bg-surface px-3 py-2 text-sm font-medium focus:not-sr-only focus:fixed focus:top-3 focus:left-3">
        Skip to main content
      </a>

      <aside className="sticky top-0 hidden h-dvh lg:block">
        <SidebarContent section={section} username={username} onLogout={onLogout} />
      </aside>

      {/* Small screens: a top bar with a menu button that opens the same navigation as a sheet. */}
      <div className="sticky top-0 z-30 flex h-14 items-center gap-3 bg-navy px-4 lg:hidden">
        <RadixDialog.Root open={menuOpen} onOpenChange={setMenuOpen}>
          <RadixDialog.Trigger className="grid size-9 place-items-center rounded-md text-white hover:bg-navy-raised focus-visible:outline-white" aria-label="Open menu">
            <Menu className="size-5" aria-hidden="true" />
          </RadixDialog.Trigger>
          <RadixDialog.Portal>
            <RadixDialog.Overlay className="fixed inset-0 z-40 bg-navy/50" />
            <RadixDialog.Content className="fixed inset-y-0 left-0 z-50 w-72 max-w-[85vw]">
              <RadixDialog.Title className="sr-only">Menu</RadixDialog.Title>
              <RadixDialog.Description className="sr-only">Main navigation</RadixDialog.Description>
              <SidebarContent section={section} username={username} onLogout={onLogout} onNavigate={() => setMenuOpen(false)} />
              <RadixDialog.Close className="absolute top-4 right-3 grid size-9 place-items-center rounded-md text-white hover:bg-navy-raised focus-visible:outline-white" aria-label="Close menu">
                <X className="size-5" aria-hidden="true" />
              </RadixDialog.Close>
            </RadixDialog.Content>
          </RadixDialog.Portal>
        </RadixDialog.Root>
        <span className="font-semibold text-white">LabMonitor</span>
      </div>

      <main id="main" tabIndex={-1} className="min-w-0 px-4 py-6 outline-none sm:px-6 lg:px-8 lg:py-8">
        <div className="mx-auto max-w-[96rem]">{children}</div>
      </main>
    </div>
  );
}
