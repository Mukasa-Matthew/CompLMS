import { link } from '../router';
import { StatusGlyph, statusMeta, type Status } from '../ui/Status';
import { groupLabs, type MapEntry } from './labMap';

const legend: Status[] = ['online', 'degraded', 'offline', 'blocked'];

/**
 * One tile per computer, grouped by lab. Tiles are for pointer users; keyboard and screen-reader
 * users get the same information from each lab's link and written summary, and the
 * "Needs attention" list names every problem computer.
 */
export function LabMap({ entries }: { entries: MapEntry[] }) {
  const labs = groupLabs(entries);
  return (
    <div>
      <ul className="flex flex-wrap gap-x-4 gap-y-1 border-b border-line px-4 py-2.5 text-xs text-muted" aria-label="Key">
        {legend.map((s) => (
          <li key={s} className="flex items-center gap-1.5">
            <StatusGlyph status={s} />
            {statusMeta[s].label}
          </li>
        ))}
      </ul>
      <ul className="divide-y divide-line">
        {labs.map((lab) => (
          <li key={lab.filter} className="grid gap-2 px-4 py-3 md:grid-cols-[13rem_1fr] md:gap-5">
            <div className="min-w-0">
              <a href={`${link('devices')}?location=${encodeURIComponent(lab.filter)}`} className="font-medium text-ink no-underline hover:text-primary-strong hover:underline">
                {lab.label}
              </a>
              <p className="text-xs text-muted tabular-nums">{lab.summary}</p>
            </div>
            <div aria-hidden="true" className="flex flex-wrap content-start gap-[3px]">
              {lab.computers.map((c) => (
                <a
                  key={c.id}
                  href={link('devices', c.id)}
                  tabIndex={-1}
                  title={`${c.hostname} – ${statusMeta[c.status].label}`}
                  className="grid size-4 place-items-center rounded-[3px] hover:bg-line hover:ring-1 hover:ring-line-strong"
                >
                  <StatusGlyph status={c.status} size={11} />
                </a>
              ))}
            </div>
          </li>
        ))}
      </ul>
    </div>
  );
}
