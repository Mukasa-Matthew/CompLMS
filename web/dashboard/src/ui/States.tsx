import { AlertTriangle, CircleCheck, Info, OctagonAlert, RotateCw } from 'lucide-react';
import type { ReactNode } from 'react';
import { cn } from '../lib/cn';
import { Button } from './Button';

/** Placeholder lines while data loads; announced once as "Loading…". */
export function Loading({ rows = 3, className }: { rows?: number; className?: string }) {
  return (
    <div role="status" aria-live="polite" className={cn('grid gap-2.5 p-4', className)}>
      <span className="sr-only">Loading…</span>
      {Array.from({ length: rows }, (_, i) => (
        <div key={i} className={cn('h-4 animate-pulse rounded-sm bg-line', i % 3 === 0 ? 'w-11/12' : i % 3 === 1 ? 'w-3/4' : 'w-1/2')} />
      ))}
    </div>
  );
}

export function EmptyState({ title, children, action, className }: { title: string; children?: ReactNode; action?: ReactNode; className?: string }) {
  return (
    <div className={cn('grid justify-items-center gap-1.5 px-4 py-10 text-center', className)}>
      <h3 className="text-sm font-semibold text-ink">{title}</h3>
      {children && <div className="max-w-[52ch] text-sm text-muted">{children}</div>}
      {action && <div className="mt-2">{action}</div>}
    </div>
  );
}

const alertTones = {
  info: { icon: Info, className: 'border-primary/25 bg-primary-soft text-primary-strong' },
  success: { icon: CircleCheck, className: 'border-online/30 bg-online-soft text-online-ink' },
  warning: { icon: AlertTriangle, className: 'border-degraded/35 bg-degraded-soft text-degraded-ink' },
  danger: { icon: OctagonAlert, className: 'border-offline/30 bg-offline-soft text-offline-ink' },
} as const;

export function Alert({ tone = 'info', title, children, action, className }: { tone?: keyof typeof alertTones; title?: ReactNode; children?: ReactNode; action?: ReactNode; className?: string }) {
  const { icon: Icon, className: toneClass } = alertTones[tone];
  return (
    <div role={tone === 'danger' ? 'alert' : 'status'} className={cn('flex items-start gap-2.5 rounded-md border px-3 py-2.5 text-sm', toneClass, className)}>
      <Icon className="mt-0.5 size-4 shrink-0" aria-hidden="true" />
      <div className="min-w-0 flex-1">
        {title && <div className="font-semibold">{title}</div>}
        {children && <div className={title ? 'mt-0.5' : undefined}>{children}</div>}
      </div>
      {action}
    </div>
  );
}

/** A request failed: say what happened and offer to try again. */
export function ErrorState({ message, onRetry, className }: { message: string | undefined; onRetry?: () => void; className?: string }) {
  if (!message) return null;
  return (
    <Alert
      tone="danger"
      title="Could not load this information"
      className={className}
      action={
        onRetry && (
          <Button size="sm" variant="secondary" onClick={onRetry}>
            <RotateCw aria-hidden="true" />
            Try again
          </Button>
        )
      }
    >
      {message}
    </Alert>
  );
}
