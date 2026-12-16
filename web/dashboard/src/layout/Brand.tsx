import { cn } from '../lib/cn';

export function Brand({ size = 'sidebar', className }: { size?: 'sidebar' | 'login'; className?: string }) {
  const login = size === 'login';
  return (
    <div className={cn('flex items-center', login ? 'gap-4' : 'flex-col gap-2 text-center', className)}>
      <img src="/ucu-crest-transparent-preview.png" alt="Uganda Christian University crest" className={cn('shrink-0 object-contain', login ? 'size-20' : 'size-16')} />
      <div>
        <span className={cn('font-semibold tracking-[-0.015em] text-white', login ? 'text-3xl' : 'text-[1.0625rem]')}>LabMonitor</span>
        {login && <span className="mt-1 block text-sm text-navy-ink">ICT Infrastructure Management</span>}
      </div>
    </div>
  );
}
