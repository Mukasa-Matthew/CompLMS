import type { ReactNode } from 'react';
import type { ChangeRow } from '../api';
import { ago, dateTime, percent, statusLabel } from '../format';
import { link } from '../router';

export function StatusBadge({ status }: { status: string }) {
  return (
    <span className={`badge ${status}`}>
      <span className="dot" />
      {statusLabel(status)}
    </span>
  );
}

export function HealthBadge({ health }: { health: string | null | undefined }) {
  if (!health) return <span className="faint">—</span>;
  const tone = health === 'Healthy' ? 'green' : health === 'Warning' ? 'amber' : health === 'Unhealthy' ? 'red' : '';
  return <span className={`badge ${tone}`}>{health}</span>;
}

/** Horizontal usage bar; amber from 80%, red from 90%. */
export function Usage({ value }: { value: number | null | undefined }) {
  if (value === null || value === undefined) return <span className="faint">—</span>;
  const clamped = Math.max(0, Math.min(100, value));
  const tone = clamped >= 90 ? 'red' : clamped >= 80 ? 'amber' : '';
  return (
    <div className="usage" title={percent(value)}>
      <div className="track">
        <div className={`fill ${tone}`} style={{ width: `${clamped}%` }} />
      </div>
      <span className="text">{percent(value)}</span>
    </div>
  );
}

export function Panel({ title, actions, children, className }: { title?: ReactNode; actions?: ReactNode; children: ReactNode; className?: string }) {
  return (
    <section className={`panel ${className ?? ''}`}>
      {title !== undefined && (
        <div className="panel-header">
          <h2>{title}</h2>
          {actions}
        </div>
      )}
      {children}
    </section>
  );
}

export function Loading() {
  return <div className="loading">Loading…</div>;
}

export function ErrorAlert({ message }: { message: string | undefined }) {
  if (!message) return null;
  return <div className="alert error">{message}</div>;
}

export function Empty({ title, children }: { title: string; children?: ReactNode }) {
  return (
    <div className="empty">
      <h3>{title}</h3>
      {children}
    </div>
  );
}

export function Facts({ items }: { items: [string, ReactNode][] }) {
  return (
    <dl className="facts">
      {items.map(([label, value]) => (
        <div key={label} style={{ display: 'contents' }}>
          <dt>{label}</dt>
          <dd>{value === null || value === undefined || value === '' ? <span className="faint">—</span> : value}</dd>
        </div>
      ))}
    </dl>
  );
}

const changeIcons: Record<string, string> = { added: '+', removed: '−', changed: '~' };

const categoryLabels: Record<string, string> = {
  computer: 'Computer',
  operatingSystem: 'Windows',
  processor: 'Processor',
  memory: 'Memory',
  storage: 'Storage',
  network: 'Network',
  software: 'Software',
};

export function categoryLabel(category: string): string {
  return categoryLabels[category] ?? category;
}

export const changeCategories = Object.keys(categoryLabels);

export function ChangeFeed({ changes, showDevice = true }: { changes: ChangeRow[]; showDevice?: boolean }) {
  if (changes.length === 0) {
    return <Empty title="No changes yet">Hardware and software changes appear here as PCs report them.</Empty>;
  }
  return (
    <ul className="feed">
      {changes.map((c) => (
        <li key={c.id}>
          <span className={`icon ${c.changeType}`}>{changeIcons[c.changeType] ?? '•'}</span>
          <div className="body">
            <div>{c.summary}</div>
            <div className="meta">
              {showDevice && (
                <>
                  <a href={link('devices', c.deviceId)}>{c.hostname}</a>
                  {c.location && ` · ${c.location}`}
                  {' · '}
                </>
              )}
              <span title={dateTime(c.detectedAt)}>{ago(c.detectedAt)}</span>
            </div>
          </div>
          <span className="badge">{categoryLabel(c.category)}</span>
        </li>
      ))}
    </ul>
  );
}
