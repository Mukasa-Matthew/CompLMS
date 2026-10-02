import { useMemo, useRef, useState, type PointerEvent } from 'react';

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

/** Percentage (0–100) line chart over time with a hover readout. Gaps in data break the line. */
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

  const hoverTime = hover === null ? undefined : times[hover];
  const tooltipLeft = hoverTime === undefined ? 0 : (x(hoverTime) / width) * 100;

  return (
    <div className="chart">
      <svg
        ref={svgRef}
        viewBox={`0 0 ${width} ${height}`}
        onPointerMove={onMove}
        onPointerLeave={() => setHover(null)}
        role="img"
        aria-label="Performance chart"
      >
        {[0, 25, 50, 75, 100].map((v) => (
          <g key={v}>
            <line className="gridline" x1={PAD.left} x2={width - PAD.right} y1={y(v)} y2={y(v)} />
            <text className="axis-label" x={PAD.left - 8} y={y(v) + 4} textAnchor="end">
              {v}%
            </text>
          </g>
        ))}
        {xTicks.map((tick, i) => (
          <text
            key={tick.t}
            className="axis-label"
            x={x(tick.t)}
            y={height - 6}
            textAnchor={i === 0 ? 'start' : i === xTicks.length - 1 ? 'end' : 'middle'}
          >
            {tick.label}
          </text>
        ))}
        {paths.map((p) => (
          <path key={p.key} d={p.d} fill="none" stroke={p.color} strokeWidth={2} strokeLinejoin="round" strokeLinecap="round" />
        ))}
        {hoverTime !== undefined && hover !== null && (
          <g>
            <line className="cursor" x1={x(hoverTime)} x2={x(hoverTime)} y1={PAD.top} y2={PAD.top + innerH} />
            {series.map((s) => {
              const v = s.values[hover];
              return v === null || v === undefined ? null : (
                <circle key={s.key} cx={x(hoverTime)} cy={y(v)} r={3.5} fill="#fff" stroke={s.color} strokeWidth={2} />
              );
            })}
          </g>
        )}
      </svg>
      {hoverTime !== undefined && hover !== null && (
        <div
          className="chart-tooltip"
          style={tooltipLeft > 60 ? { right: `${100 - tooltipLeft + 1}%` } : { left: `${tooltipLeft + 1}%` }}
        >
          <div className="strong">{new Date(hoverTime).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' })}</div>
          {series.map((s) => {
            const v = s.values[hover];
            return (
              <div key={s.key}>
                <span className="swatch" style={{ background: s.color, display: 'inline-block', width: 8, height: 8, marginRight: 6, borderRadius: 2 }} />
                {s.label}: {v === null || v === undefined ? '—' : `${v.toFixed(1)}%`}
              </div>
            );
          })}
        </div>
      )}
    </div>
  );
}

export function Legend({ series }: { series: Pick<Series, 'key' | 'label' | 'color'>[] }) {
  return (
    <div className="chart-legend">
      {series.map((s) => (
        <span key={s.key}>
          <span className="swatch" style={{ background: s.color }} />
          {s.label}
        </span>
      ))}
    </div>
  );
}
