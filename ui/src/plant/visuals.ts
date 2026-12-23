import type { ActiveAlertDto, AlertSeverity, ReadingDto } from '../events'

/** The flow at which the particles in a pipe move at their full speed, in gallons a minute. */
export const FULL_FLOW = 450
/** The bearing housing starts to glow at this temperature and is fully red at the one below, in °C. */
export const GLOW_FROM = 55
export const GLOW_FULL = 100
/** The skid starts to shake at this vibration and shakes its hardest at the one below, in mm/s. */
export const SHAKE_FROM = 1.6
export const SHAKE_FULL = 8
/** The top of the pressure gauge's scale, in psi. */
export const GAUGE_MAX = 150
/** How far the gauge's needle swings either side of straight up, in radians. */
export const GAUGE_SWEEP = (3 * Math.PI) / 4

export interface Beacon {
  /** The pump's most severe active alert, or off when it has none. */
  color: 'off' | AlertSeverity
  /** True while an alert of that severity is still waiting to be acknowledged. */
  flashing: boolean
}

/** What to draw for one pump. Every value comes from its last reading and its active alerts. */
export interface PumpVisual {
  /** False when the motor draws no current: the impeller coasts to a stop. */
  running: boolean
  /** How fast the particles in the pipes move, as a fraction of full speed. Not capped at 1. */
  flow: number
  /** 0 for a cool bearing housing, 1 for one glowing red. */
  glow: number
  /** 0 for a still skid, 1 for one shaking its hardest. */
  shake: number
  /** The gauge needle's angle from straight up, in radians. Negative is to the left. */
  gaugeAngle: number
  beacon: Beacon
}

/** A pump that has not reported yet: still, cool, needle on zero, beacon off. */
export const idleVisual: PumpVisual = {
  running: false,
  flow: 0,
  glow: 0,
  shake: 0,
  gaugeAngle: -GAUGE_SWEEP,
  beacon: { color: 'off', flashing: false },
}

function fraction(value: number, from: number, to: number): number {
  return Math.min(1, Math.max(0, (value - from) / (to - from)))
}

/** The beacon for one pump: the color of its most severe active alert, flashing until that is acknowledged. */
export function beaconFor(deviceId: string, activeAlerts: ActiveAlertDto[]): Beacon {
  const own = activeAlerts.filter((alert) => alert.deviceId === deviceId)
  if (own.length === 0) {
    return { color: 'off', flashing: false }
  }

  const color: AlertSeverity = own.some((alert) => alert.severity === 'critical') ? 'critical' : 'warning'
  return { color, flashing: own.some((alert) => alert.severity === color && !alert.acknowledged) }
}

export function pumpVisual(deviceId: string, reading: ReadingDto | undefined, activeAlerts: ActiveAlertDto[]): PumpVisual {
  const beacon = beaconFor(deviceId, activeAlerts)
  if (reading === undefined) {
    return { ...idleVisual, beacon }
  }

  return {
    running: reading.motorCurrent > 0,
    flow: Math.max(0, reading.flow) / FULL_FLOW,
    glow: fraction(reading.temperature, GLOW_FROM, GLOW_FULL),
    shake: fraction(reading.vibration, SHAKE_FROM, SHAKE_FULL),
    gaugeAngle: -GAUGE_SWEEP + 2 * GAUGE_SWEEP * fraction(reading.pressure, 0, GAUGE_MAX),
    beacon,
  }
}

/**
 * Moves a speed toward its target, quickly at first and then more slowly, the way a rotor with inertia
 * does. After one time constant it has covered about 63% of the gap.
 */
export function approach(current: number, target: number, seconds: number, timeConstant: number): number {
  return target + (current - target) * Math.exp(-seconds / timeConstant)
}
