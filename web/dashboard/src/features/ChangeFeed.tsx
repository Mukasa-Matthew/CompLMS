import { Minus, PenLine, Plus } from 'lucide-react';
import type { ChangeRow } from '../api';
import { ago, dateTime } from '../format';
import { cn } from '../lib/cn';
import { link } from '../router';
import { Badge } from '../ui/Badge';
import { EmptyState } from '../ui/States';
import { OperatingSystemIcon, SoftwareIcon } from '../ui/InventoryIcons';

const categoryLabels: Record<string, string> = {
  computer: 'Computer',
  operatingSystem: 'Windows',
  processor: 'Processor',
  memory: 'Memory',
  storage: 'Storage',
  network: 'Network',
  software: 'Software',
};

export function categoryLabel(category: string): string {
  return categoryLabels[category] ?? category;
}

export const changeCategories = Object.keys(categoryLabels);

const kinds: Record<string, { icon: typeof Plus; label: string; className: string }> = {
  added: { icon: Plus, label: 'Added', className: 'bg-online-soft text-online-ink' },
  removed: { icon: Minus, label: 'Removed', className: 'bg-offline-soft text-offline-ink' },
  changed: { icon: PenLine, label: 'Changed', className: 'bg-primary-soft text-primary-strong' },
};

export function ChangeFeed({ changes, showDevice = true }: { changes: ChangeRow[]; showDevice?: boolean }) {
  if (changes.length === 0) {
    return <EmptyState title="No changes yet">Hardware and software changes appear here as computers report them.</EmptyState>;
  }
  return (
    <ul className="divide-y divide-line">
      {changes.map((c) => {
        const kind = kinds[c.changeType] ?? kinds.changed!;
        const Icon = kind.icon;
        return (
          <li key={c.id} className="flex items-start gap-3 px-4 py-3">
            {c.category === 'software' ? <SoftwareIcon name={c.subject} size={24} /> : c.category === 'operatingSystem' ? <OperatingSystemIcon name="Windows" /> : <span className={cn('mt-0.5 grid size-6 shrink-0 place-items-center rounded-full', kind.className)}>
              <Icon className="size-3.5" aria-hidden="true" />
              <span className="sr-only">{kind.label}</span>
            </span>}
            <div className="min-w-0 flex-1">
              <p className="break-words text-ink">{c.summary}</p>
              {!showDevice && (c.previousValue || c.currentValue) && <dl className="mt-2 grid gap-1 text-xs text-muted"><div><dt className="inline font-medium">Previous: </dt><dd className="inline break-words">{c.previousValue ?? '—'}</dd></div><div><dt className="inline font-medium">Current: </dt><dd className="inline break-words">{c.currentValue ?? '—'}</dd></div></dl>}
              <p className="mt-0.5 text-xs text-muted">
                {showDevice && (
                  <>
                    <a href={link('devices', c.deviceId)} className="font-medium">
                      {c.hostname}
                    </a>
                    {c.location && <span>, {c.location}</span>}
                    <span aria-hidden="true"> – </span>
                  </>
                )}
                <time dateTime={c.detectedAt} title={dateTime(c.detectedAt)}>
                  {ago(c.detectedAt)}
                </time>
              </p>
            </div>
            <Badge>{categoryLabel(c.category)}</Badge>
          </li>
        );
      })}
    </ul>
  );
}
