import type { ReactNode } from 'react';

/** Label/value pairs; empty values show a dash. */
export function Facts({ items }: { items: [string, ReactNode][] }) {
  return (
    <dl className="grid grid-cols-[minmax(8rem,auto)_1fr] gap-x-4 gap-y-2 text-sm">
      {items.map(([label, value]) => (
        <div key={label} className="contents">
          <dt className="text-muted">{label}</dt>
          <dd className="min-w-0 break-words text-ink">{value === null || value === undefined || value === '' ? <span className="text-muted">—</span> : value}</dd>
        </div>
      ))}
    </dl>
  );
}
