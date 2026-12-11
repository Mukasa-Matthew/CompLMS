import { percent } from '../format';
import { cn } from '../lib/cn';

/** Usage bar for CPU, memory and disk: amber from 80%, red from 90%. The number is always shown beside it. */
export function Usage({ value, label }: { value: number | null | undefined; label?: string }) {
  if (value === null || value === undefined) return <span className="text-muted">—</span>;
  const clamped = Math.max(0, Math.min(100, value));
  const tone = clamped >= 90 ? 'bg-offline' : clamped >= 80 ? 'bg-degraded' : 'bg-primary';
  return (
    <div className="flex min-w-24 items-center gap-2" title={label ? `${label}: ${percent(value)}` : percent(value)}>
      <div className="h-1.5 flex-1 overflow-hidden rounded-full bg-line" aria-hidden="true">
        <div className={cn('h-full rounded-full', tone)} style={{ width: `${clamped}%` }} />
      </div>
      <span className="w-9 text-right text-xs text-ink tabular-nums">{percent(value)}</span>
    </div>
  );
}
