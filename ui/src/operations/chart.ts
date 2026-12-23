import type { AlertDto, AlertSeverity, AlertType, HistoryPoint, Limits } from '../events'
import type { MeasureKey } from './history'

// The drawing's own units. The SVG scales to the width it is given.
export const WIDTH = 300
export const HEIGHT = 132
export const PLOT = { left: 32, right: 292, top: 12, bottom: 110 }

export interface LimitLine {
  value: number
  level: 'warning' | 'critical'
}

export interface Measure {
  key: MeasureKey
  label: string
  unit: string
  digits: number
  /** The range drawn when the values and limits all fit inside it, so a healthy pump's line does not fill the chart with noise. */
  base: [number, number]
  /** True for a measurement that must stay above its limit, where the others must stay below theirs. */
  lowIsBad?: true
  limits: (limits: Limits) => LimitLine[]
}

export const measures: Measure[] = [
  {
    key: 'pressure',
    label: 'Pressure',
    unit: 'psi',
    digits: 1,
    base: [40, 110],
    limits: (l) => [{ value: l.pressure, level: 'critical' }],
  },
  {
    key: 'vibration',
    label: 'Vibration',
    unit: 'mm/s',
    digits: 1,
    base: [0, 8],
    limits: (l) => [
      { value: l.vibrationWarning, level: 'warning' },
      { value: l.vibrationCritical, level: 'critical' },
    ],
  },
  {
    key: 'temperature',
    label: 'Bearing temperature',
    unit: '°C',
    digits: 1,
    base: [30, 100],
    limits: (l) => [
      { value: l.temperatureWarning, level: 'warning' },
      { value: l.temperatureCritical, level: 'critical' },
    ],
  },
  {
    key: 'flow',
    label: 'Flow',
    unit: 'gpm',
    digits: 0,
    base: [0, 450],
    lowIsBad: true,
    limits: (l) => [{ value: l.flowLow, level: 'critical' }],
  },
]

/** The base range, widened just enough to hold every value. */
export function domain(base: [number, number], values: number[]): [number, number] {
  return [Math.min(base[0], ...values), Math.max(base[1], ...values)]
}

/** Maps a value from one range onto another, in a straight line. A range of no width maps to the start. */
export function scale(from: [number, number], to: [number, number]): (value: number) => number {
  const width = from[1] - from[0]
  return (value) => (width === 0 ? to[0] : to[0] + ((value - from[0]) / width) * (to[1] - to[0]))
}

/**
 * Splits points into runs with no gap between them. A pump that was silent, or a host that was down,
 * leaves a hole in the line instead of a straight stroke across time nobody measured.
 */
export function segments(points: HistoryPoint[], bucketSeconds: number): HistoryPoint[][] {
  const gap = Math.max(3 * bucketSeconds, 5) * 1000
  const runs: HistoryPoint[][] = []
  for (const point of points) {
    const run = runs.at(-1)
    const previous = run?.at(-1)
    if (run === undefined || previous === undefined || point.t - previous.t > gap) {
      runs.push([point])
    } else {
      run.push(point)
    }
  }

  return runs
}

/** An SVG path through the given positions, to one decimal place. */
export function path(positions: { x: number; y: number }[]): string {
  return positions.map(({ x, y }, index) => `${index === 0 ? 'M' : 'L'}${x.toFixed(1)} ${y.toFixed(1)}`).join(' ')
}

/** The point closest in time, or undefined when there are none. The earlier one wins a tie. */
export function nearest(points: HistoryPoint[], t: number): HistoryPoint | undefined {
  return points.reduce<HistoryPoint | undefined>(
    (best, point) => (best === undefined || Math.abs(point.t - t) < Math.abs(best.t - t) ? point : best),
    undefined,
  )
}

export interface LimitNote {
  level: LimitLine['level']
  /** True when the value is on the wrong side of the limit. A value exactly at it is not, as in the detector. */
  past: boolean
  text: string
}

/** One line of a chart's tooltip: where a value stands against one limit, as a percentage of that limit. */
export function limitNote(value: number, line: LimitLine, measure: Measure): LimitNote {
  const room = measure.lowIsBad ? value - line.value : line.value - value
  if (room < 0) {
    return { level: line.level, past: true, text: `past ${line.level} ${line.value}` }
  }

  const percent = ((room / line.value) * 100).toFixed(0)
  return { level: line.level, past: false, text: `${percent}% ${measure.lowIsBad ? 'above' : 'below'} ${line.level} ${line.value}` }
}

/** The alerts raised during the stretch of time the point at t stands for, oldest first. */
export function alertsNear(alerts: AlertDto[], t: number, bucketSeconds: number): AlertDto[] {
  const end = t + bucketSeconds * 1000
  return alerts
    .filter((alert) => {
      const raised = Date.parse(alert.timestamp)
      return raised >= t && raised < end
    })
    .sort((a, b) => Date.parse(a.timestamp) - Date.parse(b.timestamp))
}

export interface AlertCount {
  type: AlertType
  severity: AlertSeverity
  count: number
}

/** One entry per kind and severity of alert, in the order each was first seen, so a burst of repeats is one line. */
export function countByType(alerts: AlertDto[]): AlertCount[] {
  const counts: AlertCount[] = []
  for (const alert of alerts) {
    const known = counts.find((count) => count.type === alert.type && count.severity === alert.severity)
    if (known === undefined) {
      counts.push({ type: alert.type, severity: alert.severity, count: 1 })
    } else {
      known.count++
    }
  }

  return counts
}
