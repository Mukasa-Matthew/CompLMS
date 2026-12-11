import { cn } from '../lib/cn';

export type Status = 'online' | 'degraded' | 'offline' | 'blocked';

/** Each status has its own shape as well as its own colour, so it never depends on colour alone (WCAG 1.4.1). */
export const statusMeta: Record<Status, { label: string; ink: string; soft: string; fill: string }> = {
  online: { label: 'Online', ink: 'text-online-ink', soft: 'bg-online-soft', fill: 'var(--color-online)' },
  degraded: { label: 'Needs attention', ink: 'text-degraded-ink', soft: 'bg-degraded-soft', fill: 'var(--color-degraded)' },
  offline: { label: 'Offline', ink: 'text-offline-ink', soft: 'bg-offline-soft', fill: 'var(--color-offline)' },
  blocked: { label: 'Blocked', ink: 'text-blocked-ink', soft: 'bg-blocked-soft', fill: 'var(--color-blocked)' },
};

export function isStatus(value: string): value is Status {
  return value in statusMeta;
}

export function statusLabel(status: string): string {
  return isStatus(status) ? statusMeta[status].label : status;
}

/** Online: filled circle. Needs attention: triangle. Offline: hollow square. Blocked: slashed circle. */
export function StatusGlyph({ status, size = 10, className }: { status: Status; size?: number; className?: string }) {
  const fill = statusMeta[status].fill;
  return (
    <svg width={size} height={size} viewBox="0 0 10 10" aria-hidden="true" className={cn('shrink-0', className)}>
      {status === 'online' && <circle cx="5" cy="5" r="4.5" fill={fill} />}
      {status === 'degraded' && <path d="M5 0.5 9.6 9.2H0.4Z" fill={fill} />}
      {status === 'offline' && <rect x="1.25" y="1.25" width="7.5" height="7.5" fill="none" stroke={fill} strokeWidth="2.5" />}
      {status === 'blocked' && (
        <g fill="none" stroke={fill} strokeWidth="1.6">
          <circle cx="5" cy="5" r="4" />
          <path d="M2.2 7.8 7.8 2.2" />
        </g>
      )}
    </svg>
  );
}

export function StatusBadge({ status }: { status: string }) {
  if (!isStatus(status)) return <span className="text-muted">{status}</span>;
  const meta = statusMeta[status];
  return (
    <span className={cn('inline-flex items-center gap-1.5 rounded-full px-2 py-0.5 text-xs font-medium whitespace-nowrap', meta.soft, meta.ink)}>
      <StatusGlyph status={status} size={9} />
      {meta.label}
    </span>
  );
}
