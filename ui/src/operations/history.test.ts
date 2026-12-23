import { describe, expect, it } from 'vitest'
import type { AlertDto, HistoryPoint, ReadingDto } from '../events'
import {
  bucketSecondsFor,
  emptyHistory,
  measureOf,
  withAlerts,
  withRange,
  withReading,
  withStored,
} from './history'

const START = Date.parse('2026-01-01T12:00:00Z')

function at(seconds: number): string {
  return new Date(START + seconds * 1000).toISOString()
}

function reading(seconds: number, overrides: Partial<ReadingDto> = {}): ReadingDto {
  return {
    deviceId: 'P-101',
    timestamp: at(seconds),
    pressure: 70,
    temperature: 40,
    flow: 400,
    vibration: 1,
    motorCurrent: 42,
    sequenceNumber: 1,
    ...overrides,
  }
}

function point(seconds: number, overrides: Partial<HistoryPoint> = {}): HistoryPoint {
  return { t: START + seconds * 1000, pressure: 70, temperature: 40, flow: 400, vibration: 1, ...overrides }
}

function alert(seconds: number, overrides: Partial<AlertDto> = {}): AlertDto {
  return { type: 'pressureHigh', severity: 'critical', deviceId: 'P-101', timestamp: at(seconds), detail: 'd', ...overrides }
}

describe('bucketSecondsFor', () => {
  it.each([
    [1, 1],
    [5, 2],
    [30, 8],
    [120, 30],
  ])('%i minutes is drawn with points of %i seconds', (minutes, expected) => {
    expect(bucketSecondsFor(minutes)).toBe(expected)
  })
})

describe('withReading', () => {
  it('starts a pump with one point at the start of its stretch of time', () => {
    const history = withReading(emptyHistory(5), reading(1.5))

    expect(history.series).toEqual({ 'P-101': [point(0)] })
    expect(history.latest).toBe(START)
  })

  it('keeps the worst of the readings that fall in one stretch: highest of each, lowest flow', () => {
    let history = withReading(emptyHistory(5), reading(0, { pressure: 70, temperature: 40, flow: 400, vibration: 1 }))
    history = withReading(history, reading(1, { pressure: 130, temperature: 39, flow: 120, vibration: 0.5 }))

    expect(history.series['P-101']).toEqual([point(0, { pressure: 130, temperature: 40, flow: 120, vibration: 1 })])
  })

  it('adds a new point when the next stretch begins', () => {
    let history = withReading(emptyHistory(5), reading(0))
    history = withReading(history, reading(2, { pressure: 80 }))

    expect(history.series['P-101']).toEqual([point(0), point(2, { pressure: 80 })])
    expect(history.latest).toBe(START + 2000)
  })

  it('leaves out a reading older than the pump\'s newest point', () => {
    const before = withReading(emptyHistory(5), reading(10))

    expect(withReading(before, reading(4, { pressure: 130 }))).toBe(before)
  })

  it('keeps pumps apart', () => {
    let history = withReading(emptyHistory(5), reading(0))
    history = withReading(history, reading(0, { deviceId: 'P-102', pressure: 90 }))

    expect(history.series).toEqual({ 'P-101': [point(0)], 'P-102': [point(0, { pressure: 90 })] })
  })

  it('drops points and alerts older than the span, measured back from the newest point', () => {
    let history = withAlerts(withReading(emptyHistory(5), reading(0)), [alert(0)])
    history = withAlerts(withReading(history, reading(100)), [alert(100)])
    history = withReading(history, reading(302))

    expect(history.series['P-101']).toEqual([point(100), point(302)])
    expect(history.alerts).toEqual([alert(100)])
  })

  it('keeps a point that is exactly as old as the span', () => {
    let history = withReading(emptyHistory(5), reading(0))
    history = withReading(history, reading(300))

    expect(history.series['P-101']).toEqual([point(0), point(300)])
  })

  it('never changes the history it is given', () => {
    const before = Object.freeze(withReading(emptyHistory(5), reading(0)))
    Object.freeze(before.series)
    Object.freeze(before.series['P-101'])

    expect(() => withReading(before, reading(1, { pressure: 99 }))).not.toThrow()
  })
})

describe('withAlerts', () => {
  it('puts new alerts first, the newest of them at the front', () => {
    const history = withAlerts(withAlerts(emptyHistory(5), [alert(1)]), [alert(2), alert(3)])

    expect(history.alerts).toEqual([alert(3), alert(2), alert(1)])
  })

  it('returns the same history when there is nothing to add', () => {
    const before = emptyHistory(5)

    expect(withAlerts(before, [])).toBe(before)
  })
})

describe('withStored', () => {
  it('takes the stored points and says the host has a database', () => {
    const history = withStored(emptyHistory(5), 5, {
      stored: true,
      bucketSeconds: 2,
      series: [{ deviceId: 'P-101', points: [point(0), point(2)] }],
      alerts: [alert(1)],
    })

    expect(history.series).toEqual({ 'P-101': [point(0), point(2)] })
    expect(history.alerts).toEqual([alert(1)])
    expect([history.stored, history.latest]).toEqual([true, START + 2000])
  })

  it('keeps live points that arrived first, and merges one that shares a stretch with a stored point', () => {
    let live = withReading(emptyHistory(5), reading(2, { pressure: 130 }))
    live = withReading(live, reading(4))

    const history = withStored(live, 5, {
      stored: true,
      bucketSeconds: 2,
      series: [{ deviceId: 'P-101', points: [point(0), point(2, { flow: 100 })] }],
      alerts: [],
    })

    expect(history.series['P-101']).toEqual([point(0), point(2, { pressure: 130, flow: 100 }), point(4)])
  })

  it('with no database it keeps the live points and says so', () => {
    const live = withReading(emptyHistory(5), reading(0))

    const history = withStored(live, 5, { stored: false, bucketSeconds: 2, series: [], alerts: [] })

    expect(history.series).toEqual({ 'P-101': [point(0)] })
    expect(history.stored).toBe(false)
  })

  it('does not repeat an alert that also arrived live, and keeps the newest first', () => {
    const live = withAlerts(withReading(emptyHistory(5), reading(10)), [alert(10)])

    const history = withStored(live, 5, {
      stored: true,
      bucketSeconds: 2,
      series: [],
      alerts: [alert(10), alert(4)],
    })

    expect(history.alerts).toEqual([alert(10), alert(4)])
  })

  it('ignores an answer for a span that is no longer the chosen one', () => {
    const before = emptyHistory(30)

    expect(withStored(before, 5, { stored: true, bucketSeconds: 2, series: [{ deviceId: 'P-101', points: [point(0)] }], alerts: [] })).toBe(before)
  })
})

describe('withRange', () => {
  it('puts the points on screen into stretches of the new length, keeping the worst of each', () => {
    let history = withReading(emptyHistory(5), reading(0))
    history = withReading(history, reading(2, { pressure: 130 }))
    history = withReading(history, reading(8, { flow: 90 }))

    const wider = withRange(history, 30)

    expect([wider.minutes, wider.bucketSeconds]).toEqual([30, 8])
    expect(wider.series['P-101']).toEqual([point(0, { pressure: 130 }), point(8, { flow: 90 })])
  })

  it('a shorter span drops what no longer fits', () => {
    let history = withReading(emptyHistory(30), reading(0))
    history = withReading(history, reading(600))

    expect(withRange(history, 5).series['P-101']).toEqual([point(600)])
  })
})

describe('measureOf', () => {
  it.each([
    ['pressureHigh', 'd', 'pressure'],
    ['vibrationHigh', 'd', 'vibration'],
    ['temperatureHigh', 'd', 'temperature'],
    ['flowLow', 'd', 'flow'],
    ['trendWarning', 'pressure rising 2.00 psi each second, on course to pass 100.0 in 5 s', 'pressure'],
    ['trendWarning', 'vibration rising 0.40 mm/s each second, on course to pass 7.1 in 9 s', 'vibration'],
    ['trendWarning', 'bearing temperature rising 1.00 °C each second, on course to pass 95.0 in 9 s', 'temperature'],
    ['trendWarning', 'something else', null],
    ['deviceSilent', 'no reading for 5.2 s', null],
    ['outOfOrder', 'sequence 4 arrived after 5', null],
  ] as const)('%s "%s" belongs on the %s chart', (type, detail, expected) => {
    expect(measureOf(alert(0, { type, detail }))).toBe(expected)
  })
})
