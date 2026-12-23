import type { Limits, ReadingDto } from '../events'
import type { MeasureKey } from './history'

// The same arithmetic as src/PumpTelemetry.Dashboard/Metrics/Headroom.cs, which feeds the metric of the same name.

function clamp(percent: number): number {
  return Math.min(100, Math.max(-100, percent))
}

/** How far a value is under a limit it must stay under, as a percentage of the limit. Zero is at the limit. */
export function under(value: number, limit: number): number {
  return clamp(((limit - value) / limit) * 100)
}

/** How far a value is over a limit it must stay over, as a percentage of the limit. */
export function over(value: number, limit: number): number {
  return clamp(((value - limit) / limit) * 100)
}

export interface Headroom {
  measure: MeasureKey
  percent: number
}

/** A reading's distance to each critical limit, in the order the charts are drawn. */
export function headrooms(reading: ReadingDto, limits: Limits): Headroom[] {
  return [
    { measure: 'pressure', percent: under(reading.pressure, limits.pressure) },
    { measure: 'vibration', percent: under(reading.vibration, limits.vibrationCritical) },
    { measure: 'temperature', percent: under(reading.temperature, limits.temperatureCritical) },
    { measure: 'flow', percent: over(reading.flow, limits.flowLow) },
  ]
}

/** The measurement closest to its limit. The first one wins a tie, so the answer does not flicker. */
export function tightest(all: Headroom[]): Headroom | undefined {
  return all.reduce<Headroom | undefined>((best, next) => (best === undefined || next.percent < best.percent ? next : best), undefined)
}

/** A measurement is drawn as close to its limit from here down, in percent. */
export const CLOSE_PERCENT = 15

export type HeadroomLevel = 'ok' | 'close' | 'past'

/** How a headroom is drawn: past at or beyond the limit, close under CLOSE_PERCENT, otherwise ok. */
export function headroomLevel(percent: number): HeadroomLevel {
  if (percent <= 0) {
    return 'past'
  }

  return percent < CLOSE_PERCENT ? 'close' : 'ok'
}
