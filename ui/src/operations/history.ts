import { sameAlert } from '../alerts'
import type { AlertDto, HistoryDto, HistoryPoint, ReadingDto } from '../events'

/** The time spans the trend charts offer, in minutes. */
export const RANGES = [5, 30, 120] as const
export const DEFAULT_RANGE = 5
/** About this many points a pump, whatever the span. The host thins its stored readings the same way. */
export const TARGET_POINTS = 240
export const MARKER_LIMIT = 500

export type MeasureKey = 'pressure' | 'vibration' | 'temperature' | 'flow'

/** What the trend charts draw: each pump's points, oldest first, and the alerts raised in the same time. */
export interface History {
  minutes: number
  bucketSeconds: number
  /** False when the host has no database, so there is nothing from before this page was opened. */
  stored: boolean
  series: Record<string, HistoryPoint[]>
  /** Newest first. */
  alerts: AlertDto[]
  /** The time of the newest point, or 0 when there is none. The charts end here, not at the browser's clock. */
  latest: number
}

/** The stretch of time one point stands for: whole seconds, and at least one. */
export function bucketSecondsFor(minutes: number): number {
  return Math.max(1, Math.ceil((minutes * 60) / TARGET_POINTS))
}

export function emptyHistory(minutes: number): History {
  return { minutes, bucketSeconds: bucketSecondsFor(minutes), stored: true, series: {}, alerts: [], latest: 0 }
}

/** The worst of two points in the same stretch: the highest of everything except flow, where low is the bad direction. */
function worst(a: HistoryPoint, b: HistoryPoint): HistoryPoint {
  return {
    t: a.t,
    pressure: Math.max(a.pressure, b.pressure),
    temperature: Math.max(a.temperature, b.temperature),
    flow: Math.min(a.flow, b.flow),
    vibration: Math.max(a.vibration, b.vibration),
  }
}

/** Puts points into stretches of the given length, oldest first, keeping the worst of each stretch. */
function bucketed(points: HistoryPoint[], bucketSeconds: number): HistoryPoint[] {
  const size = bucketSeconds * 1000
  const byStart = new Map<number, HistoryPoint>()
  for (const point of points) {
    const t = Math.floor(point.t / size) * size
    const known = byStart.get(t)
    byStart.set(t, known === undefined ? { ...point, t } : worst(known, { ...point, t }))
  }

  return [...byStart.values()].sort((a, b) => a.t - b.t)
}

function newest(series: Record<string, HistoryPoint[]>): number {
  return Math.max(0, ...Object.values(series).map((points) => points.at(-1)?.t ?? 0))
}

/** Drops what is older than the span, measured back from the newest point. */
function trimmed(history: History): History {
  const from = history.latest - history.minutes * 60_000
  const series: Record<string, HistoryPoint[]> = {}
  for (const [deviceId, points] of Object.entries(history.series)) {
    series[deviceId] = points[0] !== undefined && points[0].t < from ? points.filter((point) => point.t >= from) : points
  }

  // The alerts are newest first, so the old ones are at the end. The same array is kept when none has
  // aged out, which lets a chart that has nothing new skip its redraw.
  const kept = history.alerts.filter((alert) => Date.parse(alert.timestamp) >= from).slice(0, MARKER_LIMIT)
  return { ...history, series, alerts: kept.length === history.alerts.length ? history.alerts : kept }
}

/** Changes the span. What is already on screen is kept, put into stretches of the new length. */
export function withRange(history: History, minutes: number): History {
  const bucketSeconds = bucketSecondsFor(minutes)
  const series: Record<string, HistoryPoint[]> = {}
  for (const [deviceId, points] of Object.entries(history.series)) {
    series[deviceId] = bucketed(points, bucketSeconds)
  }

  return trimmed({ ...history, minutes, bucketSeconds, series })
}

/**
 * Folds in the host's stored history. Points already on screen are kept and merged with it, because
 * live readings keep arriving while the answer is on its way, and a host with no database answers with nothing.
 * An answer for a span that is no longer the chosen one is ignored.
 */
export function withStored(history: History, minutes: number, stored: HistoryDto): History {
  if (minutes !== history.minutes) {
    return history
  }

  const series: Record<string, HistoryPoint[]> = { ...history.series }
  for (const { deviceId, points } of stored.series) {
    series[deviceId] = bucketed([...points, ...(history.series[deviceId] ?? [])], history.bucketSeconds)
  }

  const earlier = stored.alerts.filter((alert) => !history.alerts.some((live) => sameAlert(live, alert)))
  return trimmed({
    ...history,
    stored: stored.stored,
    series,
    alerts: [...history.alerts, ...earlier].sort((a, b) => Date.parse(b.timestamp) - Date.parse(a.timestamp)),
    latest: newest(series),
  })
}

/** Adds one live reading. A reading older than the pump's newest stretch is left out: it arrived out of order. */
export function withReading(history: History, reading: ReadingDto): History {
  const size = history.bucketSeconds * 1000
  const point: HistoryPoint = {
    t: Math.floor(Date.parse(reading.timestamp) / size) * size,
    pressure: reading.pressure,
    temperature: reading.temperature,
    flow: reading.flow,
    vibration: reading.vibration,
  }
  const points = history.series[reading.deviceId] ?? []
  const last = points.at(-1)
  if (last !== undefined && point.t < last.t) {
    return history
  }

  const next = last !== undefined && last.t === point.t ? [...points.slice(0, -1), worst(last, point)] : [...points, point]
  const added = { ...history, series: { ...history.series, [reading.deviceId]: next }, latest: Math.max(history.latest, point.t) }

  // Trimming copies every pump's points, so it waits until the charts' right edge has actually moved.
  return added.latest === history.latest ? added : trimmed(added)
}

/** Adds alerts raised just now, which arrive oldest first, to the front. */
export function withAlerts(history: History, alerts: AlertDto[]): History {
  return alerts.length === 0
    ? history
    : { ...history, alerts: [...alerts.toReversed(), ...history.alerts].slice(0, MARKER_LIMIT) }
}

/**
 * The measurement an alert is about, which is the chart it is marked on. A trend warning carries its
 * measurement only in its text. Null for an alert that is about the device and not one measurement.
 */
export function measureOf(alert: AlertDto): MeasureKey | null {
  switch (alert.type) {
    case 'pressureHigh':
      return 'pressure'
    case 'vibrationHigh':
      return 'vibration'
    case 'temperatureHigh':
      return 'temperature'
    case 'flowLow':
      return 'flow'
    case 'trendWarning':
      if (alert.detail.startsWith('pressure ')) return 'pressure'
      if (alert.detail.startsWith('vibration ')) return 'vibration'
      if (alert.detail.startsWith('bearing temperature ')) return 'temperature'
      return null
    default:
      return null
  }
}
