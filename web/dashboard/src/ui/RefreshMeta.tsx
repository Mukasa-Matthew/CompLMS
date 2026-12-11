import { RotateCw } from 'lucide-react';
import { useEffect, useState } from 'react';
import { Button } from './Button';

function since(date: Date, now: number): string {
  const seconds = Math.max(0, Math.round((now - date.getTime()) / 1000));
  if (seconds < 10) return 'just now';
  if (seconds < 60) return `${seconds} s ago`;
  return `${Math.round(seconds / 60)} min ago`;
}

/** "Updated 20 s ago" plus a button that reloads the page's data now. */
export function RefreshMeta({ updatedAt, onRefresh }: { updatedAt: Date | undefined; onRefresh: () => void }) {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    const timer = window.setInterval(() => setNow(Date.now()), 5000);
    return () => window.clearInterval(timer);
  }, []);
  return (
    <div className="flex items-center gap-2 text-xs text-muted">
      {updatedAt && <span>Updated {since(updatedAt, Math.max(now, updatedAt.getTime()))}</span>}
      <Button size="sm" variant="secondary" onClick={onRefresh}>
        <RotateCw aria-hidden="true" />
        Refresh
      </Button>
    </div>
  );
}
