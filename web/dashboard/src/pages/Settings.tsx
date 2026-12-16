import { FileClock, KeyRound, ScanSearch, ShieldCheck, UserRound, Users, type LucideIcon } from 'lucide-react';
import { cn } from '../lib/cn';
import { link } from '../router';
import { PageHeader } from '../ui/PageHeader';
import { Administrators } from './settings/Administrators';
import { AuditLog } from './settings/AuditLog';
import { ChangePassword } from './settings/ChangePassword';
import { EnrollmentCodes } from './settings/EnrollmentCodes';
import { ScanSettings } from './settings/ScanSettings';
import { ManagementAccess } from './settings/ManagementAccess';

type Section = { key: string; label: string; icon: LucideIcon };

const groups: { name: string; sections: Section[] }[] = [
  {
    name: 'Lab computers',
    sections: [
      { key: 'enrollment', label: 'Enrollment codes', icon: KeyRound },
      { key: 'scans', label: 'Software scans', icon: ScanSearch },
    ],
  },
  {
    name: 'People and access',
    sections: [
      { key: 'administrators', label: 'Administrators', icon: Users },
      { key: 'management', label: 'Management access', icon: ShieldCheck },
      { key: 'account', label: 'Your account', icon: UserRound },
    ],
  },
  {
    name: 'Records',
    sections: [{ key: 'audit', label: 'Audit log', icon: FileClock }],
  },
];

const keys = groups.flatMap((g) => g.sections.map((s) => s.key));

export function Settings({ username, tab }: { username: string; tab?: string }) {
  const selected = tab && keys.includes(tab) ? tab : 'enrollment';
  return (
    <>
      <PageHeader title="Settings" description="How computers join, who can sign in, and what is recorded." />
      <div className="grid grid-cols-[minmax(0,1fr)] items-start gap-6 xl:grid-cols-[14rem_minmax(0,1fr)]">
        <nav aria-label="Settings sections" className="min-w-0 xl:sticky xl:top-24">
          <div className="flex gap-1 overflow-x-auto pb-1 xl:grid xl:gap-5 xl:overflow-visible xl:pb-0">
            {groups.map((group) => (
              <div key={group.name} className="contents xl:grid xl:gap-1">
                <p className="hidden px-3 text-xs font-medium text-muted xl:block">{group.name}</p>
                {group.sections.map(({ key, label, icon: Icon }) => {
                  const active = selected === key;
                  return (
                    <a
                      key={key}
                      href={link('settings', key)}
                      aria-current={active ? 'page' : undefined}
                      className={cn(
                        'relative flex items-center gap-2.5 rounded-md px-3 py-2 text-sm font-medium whitespace-nowrap no-underline transition-colors',
                        'focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary',
                        active
                          ? 'bg-surface text-primary-strong shadow-[0_1px_2px_rgb(15_23_42/0.06)] ring-1 ring-line xl:before:absolute xl:before:inset-y-2 xl:before:left-0 xl:before:w-0.5 xl:before:rounded-full xl:before:bg-primary'
                          : 'text-muted hover:bg-surface/70 hover:text-ink',
                      )}
                    >
                      <Icon aria-hidden="true" className={cn('size-4 shrink-0', active ? 'text-primary' : 'text-muted')} />
                      {label}
                    </a>
                  );
                })}
              </div>
            ))}
          </div>
        </nav>
        <div className="min-w-0">
          {selected === 'enrollment' && <EnrollmentCodes />}
          {selected === 'administrators' && <Administrators username={username} />}
          {selected === 'management' && <ManagementAccess />}
          {selected === 'account' && <ChangePassword username={username} />}
          {selected === 'scans' && <ScanSettings />}
          {selected === 'audit' && <AuditLog />}
        </div>
      </div>
    </>
  );
}
