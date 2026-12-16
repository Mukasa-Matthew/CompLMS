import { Toaster as Sonner } from 'sonner';
// Sonner also injects this stylesheet at runtime, which the server's CSP (style-src 'self') blocks;
// bundling the static copy keeps toasts styled without weakening the policy.
import 'sonner/dist/styles.css';

export { toast } from 'sonner';

/** Confirmation messages after actions ("Approved", "Code revoked"); announced politely to screen readers. */
export function Toaster() {
  return (
    <Sonner
      position="bottom-right"
      closeButton
      richColors
      toastOptions={{
        classNames: {
          toast: '!rounded-lg !border !border-line !font-sans !text-sm !shadow-[0_16px_40px_-12px_rgb(8_43_104/0.28)]',
          description: '!text-muted',
        },
      }}
    />
  );
}
