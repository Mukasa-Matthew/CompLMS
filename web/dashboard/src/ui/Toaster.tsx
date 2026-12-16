import { useEffect, useState } from 'react';
import { Button } from './Button';

type Notice = { id: number; message: string; tone: 'success' | 'error'; action?: { label: string; onClick: () => void } };
type Options = Pick<Notice, 'action'>;
let nextId = 1;
let notices: Notice[] = [];
const listeners = new Set<(items: Notice[]) => void>();
const publish = () => listeners.forEach((listener) => listener(notices));
const show = (tone: Notice['tone'], message: string, options?: Options) => {
  const id = nextId++;
  notices = [...notices, { id, message, tone, ...options }];
  publish();
  window.setTimeout(() => { notices = notices.filter((notice) => notice.id !== id); publish(); }, 6000);
  return id;
};

/** CSP-safe feedback messages. This avoids libraries that inject runtime styles. */
export const toast = {
  success: (message: string, options?: Options) => show('success', message, options),
  error: (message: string, options?: Options) => show('error', message, options),
};

export function Toaster() {
  const [items, setItems] = useState(notices);
  useEffect(() => { listeners.add(setItems); return () => { listeners.delete(setItems); }; }, []);
  return <div className="pointer-events-none fixed right-4 bottom-4 z-50 grid w-[min(24rem,calc(100vw-2rem))] gap-2" aria-live="polite" aria-relevant="additions">
    {items.map((notice) => <div key={notice.id} role={notice.tone === 'error' ? 'alert' : 'status'} className={`pointer-events-auto flex items-center gap-3 rounded-md border p-3 text-sm shadow-lg ${notice.tone === 'error' ? 'border-offline/30 bg-offline-soft text-offline-ink' : 'border-online/30 bg-online-soft text-online-ink'}`}>
      <span className="min-w-0 flex-1">{notice.message}</span>
      {notice.action && <Button size="sm" variant="secondary" onClick={notice.action.onClick}>{notice.action.label}</Button>}
    </div>)}
  </div>;
}
