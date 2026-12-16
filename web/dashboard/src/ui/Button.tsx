import type { ComponentProps } from 'react';
import { cn } from '../lib/cn';

const variants = {
  primary: 'bg-primary text-white hover:bg-primary-strong disabled:bg-primary/60',
  secondary: 'border border-line-strong bg-surface text-ink hover:bg-subtle',
  danger: 'bg-offline-ink text-white hover:bg-offline-ink/90 disabled:bg-offline-ink/60',
  'danger-outline': 'border border-offline/40 bg-surface text-offline-ink hover:bg-offline-soft',
  ghost: 'text-muted hover:bg-subtle hover:text-ink',
} as const;

const sizes = {
  sm: 'h-8 gap-1.5 px-2.5 text-xs',
  md: 'h-9 gap-2 px-3.5 text-sm',
} as const;

export type ButtonProps = ComponentProps<'button'> & { variant?: keyof typeof variants; size?: keyof typeof sizes };

/** Buttons default to type="button"; pass type="submit" inside forms. */
export function Button({ variant = 'secondary', size = 'md', className, type = 'button', ...props }: ButtonProps) {
  return (
    <button
      type={type}
      className={cn(
        'inline-flex shrink-0 items-center justify-center rounded-md font-medium whitespace-nowrap transition-colors disabled:cursor-not-allowed [&_svg]:size-4 [&_svg]:shrink-0',
        variants[variant],
        sizes[size],
        className,
      )}
      {...props}
    />
  );
}
