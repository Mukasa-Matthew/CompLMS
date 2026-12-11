import { Toaster as Sonner } from 'sonner';

export { toast } from 'sonner';

/** Confirmation messages after actions ("Approved", "Code revoked"); announced politely to screen readers. */
export function Toaster() {
  return (
    <Sonner
      position="bottom-right"
      closeButton
      toastOptions={{
        classNames: {
          toast: '!rounded-md !border !border-line !bg-surface !text-ink !font-sans !text-sm !shadow-[0_8px_24px_-8px_rgb(16_36_61/0.3)]',
          description: '!text-muted',
        },
      }}
    />
  );
}
