import type { ReactNode } from 'react';
import { cn } from '../lib/cn';

export function StatCard({ label, value, icon, detail, tone = 'blue', onClick }: { label: string; value: ReactNode; icon: ReactNode; detail?: ReactNode; tone?: 'blue' | 'green' | 'amber' | 'red' | 'neutral'; onClick?: () => void }) {
  const tones = { blue: 'bg-primary-soft/50 text-primary', green: 'bg-online-soft/70 text-online-ink', amber: 'bg-degraded-soft/70 text-degraded-ink', red: 'bg-offline-soft/70 text-offline-ink', neutral: 'bg-blocked-soft/70 text-blocked-ink' };
  const content = <><span className={cn('grid size-11 shrink-0 place-items-center rounded-lg [&_svg]:size-5', tones[tone])}>{icon}</span><span className="min-w-0"><span className="block text-xs font-medium text-muted">{label}</span><span className="mt-1 flex flex-wrap items-baseline gap-2"><span className="text-2xl font-semibold tracking-tight text-ink tabular-nums">{value}</span>{detail && <span className="text-xs text-muted">{detail}</span>}</span></span></>;
  const style = cn('flex min-w-0 items-center gap-3 rounded-lg border border-line p-4 text-left', tones[tone]);
  return onClick ? <button type="button" onClick={onClick} className={cn(style, 'transition-colors hover:border-primary')}>{content}</button> : <div className={style}>{content}</div>;
}
