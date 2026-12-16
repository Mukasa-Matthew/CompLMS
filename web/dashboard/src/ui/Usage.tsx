import { percent } from '../format';

/** Usage bar for CPU, memory and disk: amber from 80%, red from 90%. The number is always shown beside it. */
export function Usage({ value, label }: { value: number | null | undefined; label?: string }) {
  if (value === null || value === undefined) return <span className="text-muted">—</span>;
  const clamped = Math.max(0, Math.min(100, value));
  const tone = clamped >= 90 ? 'text-offline' : clamped >= 80 ? 'text-degraded' : 'text-primary';
  return (
    <div className="flex min-w-24 items-center gap-2" title={label ? `${label}: ${percent(value)}` : percent(value)}>
      <progress className={`h-1.5 flex-1 ${tone}`} value={clamped} max="100" aria-label={label ? `${label}: ${percent(value)}` : percent(value)} />
      <span className="w-9 text-right text-xs text-ink tabular-nums">{percent(value)}</span>
    </div>
  );
}
