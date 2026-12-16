import { cn } from '../lib/cn';
import { link } from '../router';
import { PageHeader } from '../ui/PageHeader';
import { Administrators } from './settings/Administrators';
import { AuditLog } from './settings/AuditLog';
import { ChangePassword } from './settings/ChangePassword';
import { EnrollmentCodes } from './settings/EnrollmentCodes';
import { ScanSettings } from './settings/ScanSettings';
import { ManagementAccess } from './settings/ManagementAccess';

const sections = [
  ['enrollment', 'Enrollment codes'],
  ['administrators', 'Administrators'],
  ['management', 'Management access'],
  ['account', 'Your account'],
  ['scans', 'Software scans'],
  ['audit', 'Audit log'],
] as const;

export function Settings({ username, tab }: { username: string; tab?: string }) {
  const selected = sections.some(([key]) => key === tab) ? tab : 'enrollment';
  return (
    <>
      <PageHeader title="Settings" description="Enrollment, administrator accounts, software scans and security activity." />
      <div className="grid gap-5 lg:grid-cols-[12rem_1fr]">
        <nav aria-label="Settings sections" className="flex gap-1 overflow-x-auto lg:flex-col">
          {sections.map(([key, label]) => (
            <a
              key={key}
              href={link('settings', key)}
              aria-current={selected === key ? 'page' : undefined}
              className={cn(
                'rounded-md px-3 py-2 text-sm font-medium whitespace-nowrap no-underline',
                selected === key ? 'bg-surface text-primary-strong ring-1 ring-line' : 'text-muted hover:bg-surface hover:text-ink',
              )}
            >
              {label}
            </a>
          ))}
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
