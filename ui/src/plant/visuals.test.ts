import { describe, expect, it } from 'vitest'
import type { ActiveAlertDto, ReadingDto } from '../events'
import { GAUGE_SWEEP, approach, beaconFor, idleVisual, pumpVisual } from './visuals'

const healthy: ReadingDto = {
  deviceId: 'P-101A',
  timestamp: '2026-01-01T00:00:00+00:00',
  pressure: 75,
  temperature: 45,
  flow: 450,
  vibration: 1,
  motorCurrent: 46,
  sequenceNumber: 1,
}

function active(overrides: Partial<ActiveAlertDto> = {}): ActiveAlertDto {
  return { deviceId: 'P-101A', type: 'vibrationHigh', severity: 'warning', acknowledged: false, ...overrides }
}

describe('pumpVisual', () => {
  it('a pump that has not reported is drawn idle', () => {
    expect(pumpVisual('P-101A', undefined, [])).toEqual(idleVisual)
  })

  it('a healthy pump runs at full flow, cool and still, with its needle straight up and its beacon off', () => {
    expect(pumpVisual('P-101A', healthy, [])).toEqual({
      running: true,
      flow: 1,
      glow: 0,
      shake: 0,
      gaugeAngle: 0,
      beacon: { color: 'off', flashing: false },
    })
  })

  it('a tripped pump is stopped with nothing moving in its pipes', () => {
    const visual = pumpVisual('P-101A', { ...healthy, motorCurrent: 0, flow: 0, pressure: 7.5 }, [])

    expect(visual.running).toBe(false)
    expect(visual.flow).toBe(0)
  })

  it('the bearing glow rises from 55 degrees and is full at 100', () => {
    const glowAt = (temperature: number) => pumpVisual('P-101A', { ...healthy, temperature }, []).glow

    expect([55, 77.5, 100, 130].map(glowAt)).toEqual([0, 0.5, 1, 1])
  })

  it('the shake rises from 1.6 mm/s and is full at 8', () => {
    const shakeAt = (vibration: number) => pumpVisual('P-101A', { ...healthy, vibration }, []).shake

    expect([1.6, 8, 9].map(shakeAt)).toEqual([0, 1, 1])
    expect(shakeAt(4.8)).toBeCloseTo(0.5, 10)
  })

  it('the needle sweeps from one end of the scale at 0 psi to the other at 150 and stops there', () => {
    const angleAt = (pressure: number) => pumpVisual('P-101A', { ...healthy, pressure }, []).gaugeAngle

    expect([0, 150, 200].map(angleAt)).toEqual([-GAUGE_SWEEP, GAUGE_SWEEP, GAUGE_SWEEP])
  })

  it('a flow above full speed is not capped, so a pump running off its curve looks faster', () => {
    expect(pumpVisual('P-101A', { ...healthy, flow: 540 }, []).flow).toBe(1.2)
  })

  it('a pump that has not reported still shows its beacon', () => {
    const silent = active({ type: 'deviceSilent', severity: 'critical' })

    expect(pumpVisual('P-101A', undefined, [silent]).beacon).toEqual({ color: 'critical', flashing: true })
  })
})

describe('beaconFor', () => {
  it('is off for a pump with no active alert, whatever the other pumps are doing', () => {
    expect(beaconFor('P-101A', [active({ deviceId: 'P-201' })])).toEqual({ color: 'off', flashing: false })
  })

  it('flashes amber for a warning nobody has acknowledged', () => {
    expect(beaconFor('P-101A', [active()])).toEqual({ color: 'warning', flashing: true })
  })

  it('is steady once the warning is acknowledged', () => {
    expect(beaconFor('P-101A', [active({ acknowledged: true })])).toEqual({ color: 'warning', flashing: false })
  })

  it('takes the color of the most severe alert', () => {
    const alerts = [active(), active({ type: 'flowLow', severity: 'critical' })]

    expect(beaconFor('P-101A', alerts)).toEqual({ color: 'critical', flashing: true })
  })

  it('is steady red when the critical alert is acknowledged, even with a warning still waiting', () => {
    const alerts = [active(), active({ type: 'flowLow', severity: 'critical', acknowledged: true })]

    expect(beaconFor('P-101A', alerts)).toEqual({ color: 'critical', flashing: false })
  })
})

describe('approach', () => {
  it('covers 63% of the gap in one time constant', () => {
    expect(approach(12, 0, 1.5, 1.5)).toBeCloseTo(12 / Math.E, 10)
  })

  it('does not move when no time has passed', () => {
    expect(approach(12, 0, 0, 1.5)).toBe(12)
  })

  it('stays on a target it has reached', () => {
    expect(approach(5, 5, 3, 1.5)).toBe(5)
  })
})
