import { memo, useState, type PointerEvent } from 'react'
import { alertLabels } from '../alerts'
import type { AlertDto, HistoryPoint, Limits } from '../events'
import { alertsNear, countByType, domain, HEIGHT, limitNote, nearest, path, PLOT, scale, segments, WIDTH, type Measure } from './chart'

interface Props {
  pumpId: string
  measure: Measure
  points: HistoryPoint[]
  limits: Limits
  /** The alerts about this pump and this measurement, to mark on the time axis. */
  alerts: AlertDto[]
  /** The time span drawn, in milliseconds since 1970. */
  from: number
  to: number
  bucketSeconds: number
}

function clock(t: number): string {
  return new Date(t).toLocaleTimeString('en-GB')
}

/** One measurement of one pump over time, with its limits drawn across it and its alerts marked along the top. */
export const TrendChart = memo(function TrendChart({ pumpId, measure, points, limits, alerts, from, to, bucketSeconds }: Props) {
  const [hovered, setHovered] = useState<HistoryPoint | null>(null)

  const lines = measure.limits(limits)
  const values = points.map((point) => point[measure.key])
  const range = domain(measure.base, [...values, ...lines.map((line) => line.value)])
  const x = scale([from, to], [PLOT.left, PLOT.right])
  const y = scale(range, [PLOT.bottom, PLOT.top])
  const last = points.at(-1)
  const shown = hovered ?? last

  const hover = (event: PointerEvent<SVGRectElement>) => {
    const box = event.currentTarget.getBoundingClientRect()
    const t = from + ((event.clientX - box.left) / box.width) * (to - from)
    setHovered(nearest(points, t) ?? null)
  }

  return (
    <figure className="trend">
      <figcaption>
        <span className="trend-title">
          {measure.label} <span className="muted">{measure.unit}</span>
        </span>
        <span className="trend-readout">
          {shown === undefined ? (
            <span className="muted">no readings</span>
          ) : (
            <>
              <span className="figure-small">{shown[measure.key].toFixed(measure.digits)}</span>
              <span className="muted"> {hovered === null ? 'now' : `at ${clock(hovered.t)}`}</span>
            </>
          )}
        </span>
      </figcaption>
      <div className="trend-plot">
        <svg
          viewBox={`0 0 ${WIDTH} ${HEIGHT}`}
          role="img"
          aria-label={
            last === undefined
              ? `${pumpId} ${measure.label}: no readings`
              : `${pumpId} ${measure.label}: ${last[measure.key].toFixed(measure.digits)} ${measure.unit} now. Limits: ${lines
                  .map((line) => `${line.level} ${line.value}`)
                  .join(', ')}.`
          }
        >
          <line className="trend-axis" x1={PLOT.left} x2={PLOT.right} y1={PLOT.bottom} y2={PLOT.bottom} />
          <text className="trend-tick" x={PLOT.left - 5} y={PLOT.top + 3} textAnchor="end">
            {range[1].toFixed(0)}
          </text>
          <text className="trend-tick" x={PLOT.left - 5} y={PLOT.bottom} textAnchor="end">
            {range[0].toFixed(0)}
          </text>
          <text className="trend-tick" x={PLOT.left} y={HEIGHT - 6}>
            {clock(from).slice(0, 5)}
          </text>
          <text className="trend-tick" x={PLOT.right} y={HEIGHT - 6} textAnchor="end">
            {clock(to).slice(0, 5)}
          </text>

          {lines.map((line) => (
            <g key={line.level}>
              <line className={`limit-line limit-${line.level}`} x1={PLOT.left} x2={PLOT.right} y1={y(line.value)} y2={y(line.value)} />
              <text className="trend-tick" x={PLOT.right} y={y(line.value) - 3} textAnchor="end">
                {line.level} {line.value}
              </text>
            </g>
          ))}

          {segments(points, bucketSeconds).map((run) =>
            run.length === 1 ? (
              <circle key={run[0]!.t} className="series-dot" cx={x(run[0]!.t)} cy={y(run[0]![measure.key])} r={1.5} />
            ) : (
              <path
                key={run[0]!.t}
                className="series-line"
                d={path(run.map((point) => ({ x: x(point.t), y: y(point[measure.key]) })))}
              />
            ),
          )}

          {alerts.map((alert) => {
            const t = Date.parse(alert.timestamp)
            return t < from || t > to ? null : (
              <text
                key={`${alert.type} ${alert.timestamp} ${alert.detail}`}
                className={`alert-mark alert-mark-${alert.severity}`}
                x={x(t)}
                y={PLOT.top - 3}
                textAnchor="middle"
              >
                {alertLabels[alert.type].icon}
                <title>
                  {alertLabels[alert.type].text} ({alert.severity}) at {clock(t)}: {alert.detail}
                </title>
              </text>
            )
          })}

          {hovered !== null && (
            <g aria-hidden="true">
              <line className="crosshair" x1={x(hovered.t)} x2={x(hovered.t)} y1={PLOT.top} y2={PLOT.bottom} />
              <circle className="hover-dot" cx={x(hovered.t)} cy={y(hovered[measure.key])} r={3.5} />
            </g>
          )}
          <rect
            className="trend-hit"
            x={PLOT.left}
            y={PLOT.top}
            width={PLOT.right - PLOT.left}
            height={PLOT.bottom - PLOT.top}
            onPointerMove={hover}
            onPointerLeave={() => setHovered(null)}
          />
        </svg>
        {hovered !== null && (
          // Hung on the side of the crosshair with more room, so it never runs off the chart or hides the point.
          <div
            className="trend-tooltip"
            aria-hidden="true"
            style={
              x(hovered.t) > WIDTH / 2
                ? { right: `${(1 - x(hovered.t) / WIDTH) * 100}%` }
                : { left: `${(x(hovered.t) / WIDTH) * 100}%` }
            }
          >
            <p className="tooltip-time">{clock(hovered.t)}</p>
            <p className="tooltip-value">
              <span className="figure-small">{hovered[measure.key].toFixed(measure.digits)}</span> <span className="unit">{measure.unit}</span>
            </p>
            <ul>
              {lines.map((line) => {
                const note = limitNote(hovered[measure.key], line, measure)
                return (
                  <li key={line.level} className={note.past ? `tooltip-past tooltip-${note.level}` : undefined}>
                    {note.past ? '▲ ' : ''}
                    {note.text}
                  </li>
                )
              })}
              {countByType(alertsNear(alerts, hovered.t, bucketSeconds)).map((raised) => (
                <li key={`${raised.type} ${raised.severity}`} className={`tooltip-alert tooltip-${raised.severity}`}>
                  {alertLabels[raised.type].icon} {alertLabels[raised.type].text}
                  {raised.count > 1 && ` ×${raised.count}`}
                </li>
              ))}
            </ul>
            <p className="tooltip-note">worst value of {bucketSeconds} s</p>
          </div>
        )}
      </div>
    </figure>
  )
})
