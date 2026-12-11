import { cn } from '../lib/cn';

/**
 * Text-only institutional branding. The UCU crest is added only from an authentic, approved file;
 * none is in the repository yet, so nothing is drawn in its place.
 */
export function Brand({ size = 'sidebar', className }: { size?: 'sidebar' | 'login'; className?: string }) {
  const login = size === 'login';
  return (
    <div className={cn('grid', login ? 'gap-2' : 'gap-0.5', className)}>
      <span className={cn('font-semibold tracking-[-0.015em] text-white', login ? 'text-3xl' : 'text-[1.0625rem]')}>LabMonitor</span>
      <span className={cn('text-navy-ink', login ? 'text-base' : 'text-xs leading-snug')}>
        Uganda Christian University
        <br />
        ICT Infrastructure Management
      </span>
    </div>
  );
}
