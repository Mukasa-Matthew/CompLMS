import { useMemo, useRef, useState, type KeyboardEvent, type PointerEvent } from 'react';

export interface Series {
  key: string;
  label: string;
  color: string;
  values: (number | null)[];
}

interface Props {
  times: number[];
  series: Series[];
  /** Chart width in SVG units; it scales to the container. */
  width?: number;
  height?: number;
}

const PAD = { top: 12, right: 14, bottom: 26, left: 40 };

/** Average and peak of a series, ignoring gaps; null when there is no data. */
export function seriesStats(values: (number | null)[]): { average: number; peak: number } | null {
  const known = values.filter((v): v is number => v !== null);
  if (known.length === 0) return null;
  return { average: known.reduce((a, b) => a + b, 0) / known.length, peak: Math.max(...known) };
}

const when = (t: number) => new Date(t).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' });

/**
 * Percentage (0–100) line chart over time. Gaps in data break the line.
 * Pointer users hover; keyboard users focus the chart and use the arrow keys, Home and End.
 */
export function LineChart({ times, series, width = 900, height = 260 }: Props) {
  const svgRef = useRef<SVGSVGElement>(null);
  const [hover, setHover] = useState<number | null>(null);

  const innerW = width - PAD.left - PAD.right;
  const innerH = height - PAD.top - PAD.bottom;
  const t0 = times[0] ?? 0;
  const t1 = times[times.length - 1] ?? 1;
  const span = Math.max(1, t1 - t0);

  const x = (t: number) => PAD.left + ((t - t0) / span) * innerW;
  const y = (v: number) => PAD.top + innerH - (Math.max(0, Math.min(100, v)) / 100) * innerH;

  // A gap of more than 3x the typical sample spacing means the PC was off; don't draw across it.
  const gap = useMemo(() => {
    if (times.length < 3) return Infinity;
    const deltas = times.slice(1).map((t, i) => t - (times[i] ?? t)).sort((a, b) => a - b);
    return (deltas[Math.floor(deltas.length / 2)] ?? 0) * 3 + 60_000;
  }, [times]);

  const paths = series.map((s) => {
    let d = '';
    let pen = false;
    s.values.forEach((v, i) => {
      const t = times[i];
      const prev = times[i - 1];
      if (v === null || t === undefined) {
        pen = false;
        return;
      }
      const broken = prev !== undefined && t - prev > gap;
      d += `${pen && !broken ? 'L' : 'M'}${x(t).toFixed(1)},${y(v).toFixed(1)}`;
      pen = true;
    });
    return { ...s, d };
  });

  const xTicks = useMemo(() => {
    const count = 6;
    const showDate = span > 36 * 3600_000;
    return Array.from({ length: count }, (_, i) => {
      const t = t0 + (span * i) / (count - 1);
      const label = new Date(t).toLocaleString(undefined, showDate ? { month: 'short', day: 'numeric' } : { hour: '2-digit', minute: '2-digit' });
      return { t, label };
    });
  }, [t0, span]);

  const onMove = (e: PointerEvent<SVGSVGElement>) => {
    const svg = svgRef.current;
    if (!svg || times.length === 0) return;
    const rect = svg.getBoundingClientRect();
    const sx = ((e.clientX - rect.left) / rect.width) * width;
    const target = t0 + ((sx - PAD.left) / innerW) * span;
    let best = 0;
    for (let i = 1; i < times.length; i++) {
      if (Math.abs((times[i] ?? 0) - target) < Math.abs((times[best] ?? 0) - target)) best = i;
    }
    setHover(best);
  };

  const onKeyDown = (e: KeyboardEvent<HTMLDivElement>) => {
    if (times.length === 0) return;
    const last = times.length - 1;
    const next =
      e.key === 'ArrowRight' ? (hover === null ? 0 : Math.min(last, hover + 1))
      : e.key === 'ArrowLeft' ? (hover === null ? last : Math.max(0, hover - 1))
      : e.key === 'Home' ? 0
      : e.key === 'End' ? last
      : e.key === 'Escape' ? null
      : undefined;
    if (next === undefined) return;
    e.preventDefault();
    setHover(next);
  };

  const hoverTime = hover === null ? undefined : times[hover];
  const tooltipLeft = hoverTime === undefined ? 0 : (x(hoverTime) / width) * 100;
  const readout = (i: number) => series.map((s) => `${s.label}: ${s.values[i] === null || s.values[i] === undefined ? 'no data' : `${s.values[i]!.toFixed(1)}%`}`).join(', ');

  return (
    <div
      role="group"
      aria-label="Performance chart. Use the left and right arrow keys to read each sample."
      tabIndex={0}
      onKeyDown={onKeyDown}
      onBlur={() => setHover(null)}
      className="relative rounded-md focus-visible:outline-offset-4"
    >
      <svg ref={svgRef} viewBox={`0 0 ${width} ${height}`} onPointerMove={onMove} onPointerLeave={() => setHover(null)} aria-hidden="true" className="block h-auto w-full touch-pan-y">
        {[0, 25, 50, 75, 100].map((v) => (
          <g key={v}>
            <line x1={PAD.left} x2={width - PAD.right} y1={y(v)} y2={y(v)} stroke="var(--color-line)" />
            <text x={PAD.left - 8} y={y(v) + 4} textAnchor="end" className="fill-muted text-[11px] tabular-nums">
              {v}%
            </text>
          </g>
        ))}
        {xTicks.map((tick, i) => (
          <text key={tick.t} x={x(tick.t)} y={height - 6} textAnchor={i === 0 ? 'start' : i === xTicks.length - 1 ? 'end' : 'middle'} className="fill-muted text-[11px] tabular-nums">
            {tick.label}
          </text>
        ))}
        {paths.map((p) => (
          <path key={p.key} d={p.d} fill="none" stroke={p.color} strokeWidth={2} strokeLinejoin="round" strokeLinecap="round" />
        ))}
        {hoverTime !== undefined && hover !== null && (
          <g>
            <line x1={x(hoverTime)} x2={x(hoverTime)} y1={PAD.top} y2={PAD.top + innerH} stroke="var(--color-line-strong)" strokeDasharray="3 3" />
            {series.map((s) => {
              const v = s.values[hover];
              return v === null || v === undefined ? null : <circle key={s.key} cx={x(hoverTime)} cy={y(v)} r={3.5} fill="#fff" stroke={s.color} strokeWidth={2} />;
            })}
          </g>
        )}
      </svg>
      <div role="status" aria-live="polite" className="sr-only">
        {hoverTime !== undefined && hover !== null ? `${when(hoverTime)}. ${readout(hover)}` : ''}
      </div>
      {hoverTime !== undefined && hover !== null && (
        <div
          aria-hidden="true"
          className="pointer-events-none absolute top-2 z-10 grid gap-0.5 rounded-md border border-line bg-surface px-2.5 py-2 text-xs shadow-[0_8px_24px_-8px_rgb(16_36_61/0.3)] tabular-nums"
          style={tooltipLeft > 60 ? { right: `${100 - tooltipLeft + 1}%` } : { left: `${tooltipLeft + 1}%` }}
        >
          <div className="font-semibold">{when(hoverTime)}</div>
          {series.map((s) => {
            const v = s.values[hover];
            return (
              <div key={s.key} className="flex items-center gap-1.5">
                <span className="size-2 rounded-[2px]" style={{ background: s.color }} />
                {s.label}: {v === null || v === undefined ? '—' : `${v.toFixed(1)}%`}
              </div>
            );
          })}
        </div>
      )}
    </div>
  );
}

/** Colour key plus average and peak for each series, so the chart's message is also available as text. */
export function Legend({ series }: { series: Series[] }) {
  return (
    <ul className="flex flex-wrap gap-x-6 gap-y-2 text-sm">
      {series.map((s) => {
        const stats = seriesStats(s.values);
        return (
          <li key={s.key} className="flex items-center gap-2">
            <span aria-hidden="true" className="h-0.5 w-4 rounded-full" style={{ background: s.color, height: 3 }} />
            <span className="font-medium">{s.label}</span>
            <span className="text-muted tabular-nums">{stats ? `average ${Math.round(stats.average)}%, peak ${Math.round(stats.peak)}%` : 'no data'}</span>
          </li>
        );
      })}
    </ul>
  );
}
