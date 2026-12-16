import type { ReactNode } from 'react';
import { cn } from '../lib/cn';

const tones = {
  neutral: 'bg-blocked-soft text-blocked-ink',
  info: 'bg-primary-soft text-primary-strong',
  success: 'bg-online-soft text-online-ink',
  warning: 'bg-degraded-soft text-degraded-ink',
  danger: 'bg-offline-soft text-offline-ink',
} as const;

export type Tone = keyof typeof tones;

export function Badge({ tone = 'neutral', className, children }: { tone?: Tone; className?: string; children: ReactNode }) {
  return <span className={cn('inline-flex items-center gap-1 rounded-sm px-1.5 py-0.5 text-xs font-medium whitespace-nowrap', tones[tone], className)}>{children}</span>;
}

/** Disk health as reported by Windows. */
export function HealthBadge({ health }: { health: string | null | undefined }) {
  if (!health) return <span className="text-muted">—</span>;
  const tone: Tone = health === 'Healthy' ? 'success' : health === 'Warning' ? 'warning' : health === 'Unhealthy' ? 'danger' : 'neutral';
  return <Badge tone={tone}>{health}</Badge>;
}
