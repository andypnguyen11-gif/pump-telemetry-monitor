import { describe, expect, it } from 'vitest'
import type { AlertDto, HistoryPoint, Limits } from '../events'
import { alertsNear, countByType, domain, limitNote, measures, nearest, path, scale, segments } from './chart'

function point(seconds: number): HistoryPoint {
  return { t: seconds * 1000, pressure: 70, temperature: 40, flow: 400, vibration: 1 }
}

describe('domain', () => {
  it('is the base range when every value fits inside it', () => {
    expect(domain([40, 110], [70, 100])).toEqual([40, 110])
  })

  it('widens to hold a value outside the base range, on either side', () => {
    expect(domain([40, 110], [20, 131.5])).toEqual([20, 131.5])
  })

  it('is the base range when there are no values', () => {
    expect(domain([0, 8], [])).toEqual([0, 8])
  })
})

describe('scale', () => {
  it('maps the ends and the middle of one range onto another', () => {
    const y = scale([0, 100], [110, 10])

    expect([y(0), y(50), y(100)]).toEqual([110, 60, 10])
  })

  it('maps everything to the start when the range has no width', () => {
    expect(scale([5, 5], [32, 292])(5)).toBe(32)
  })
})

describe('segments', () => {
  it('keeps points with no gap between them in one run', () => {
    expect(segments([point(0), point(2), point(4)], 2)).toEqual([[point(0), point(2), point(4)]])
  })

  it('does not break at exactly three stretches', () => {
    expect(segments([point(0), point(6)], 2)).toEqual([[point(0), point(6)]])
  })

  it('starts a new run after a gap longer than three stretches', () => {
    expect(segments([point(0), point(2), point(10), point(12)], 2)).toEqual([
      [point(0), point(2)],
      [point(10), point(12)],
    ])
  })

  it('allows five seconds between points of one second, since a pump sends as rarely as twice a second', () => {
    expect(segments([point(0), point(5), point(11)], 1)).toEqual([[point(0), point(5)], [point(11)]])
  })

  it('gives no runs for no points', () => {
    expect(segments([], 2)).toEqual([])
  })
})

describe('path', () => {
  it('moves to the first position and draws a line to each of the others', () => {
    expect(
      path([
        { x: 32, y: 110 },
        { x: 40.25, y: 61.04 },
        { x: 48.5, y: 12 },
      ]),
    ).toBe('M32.0 110.0 L40.3 61.0 L48.5 12.0')
  })
})

describe('nearest', () => {
  const points = [point(0), point(2), point(4)]

  it('is the point closest in time', () => {
    expect(nearest(points, 2900)).toEqual(point(2))
    expect(nearest(points, 3100)).toEqual(point(4))
  })

  it('is the earlier point when two are equally close', () => {
    expect(nearest(points, 3000)).toEqual(point(2))
  })

  it('is undefined when there are no points', () => {
    expect(nearest([], 0)).toBeUndefined()
  })
})

describe('measures', () => {
  const limits: Limits = {
    pressure: 100,
    vibrationWarning: 2.8,
    vibrationCritical: 7.1,
    temperatureWarning: 80,
    temperatureCritical: 95,
    flowLow: 150,
  }

  it('draws each measurement with the limits the detector alerts on', () => {
    expect(measures.map((measure) => [measure.key, measure.limits(limits)])).toEqual([
      ['pressure', [{ value: 100, level: 'critical' }]],
      [
        'vibration',
        [
          { value: 2.8, level: 'warning' },
          { value: 7.1, level: 'critical' },
        ],
      ],
      [
        'temperature',
        [
          { value: 80, level: 'warning' },
          { value: 95, level: 'critical' },
        ],
      ],
      ['flow', [{ value: 150, level: 'critical' }]],
    ])
  })
})

describe('limitNote', () => {
  const pressure = measures.find((measure) => measure.key === 'pressure')!
  const flow = measures.find((measure) => measure.key === 'flow')!

  it('says how far under a limit a value is, as a percentage of the limit', () => {
    expect(limitNote(75, { value: 100, level: 'critical' }, pressure)).toEqual({ level: 'critical', past: false, text: '25% below critical 100' })
  })

  it('says a value over the limit is past it', () => {
    expect(limitNote(130, { value: 100, level: 'critical' }, pressure)).toEqual({ level: 'critical', past: true, text: 'past critical 100' })
  })

  it('does not count a value exactly at the limit as past it, because that does not alert', () => {
    expect(limitNote(2.8, { value: 2.8, level: 'warning' }, measures[1]!)).toEqual({ level: 'warning', past: false, text: '0% below warning 2.8' })
  })

  it('measures flow the other way round, because flow must stay above its limit', () => {
    expect(limitNote(450, { value: 150, level: 'critical' }, flow)).toEqual({ level: 'critical', past: false, text: '200% above critical 150' })
    expect(limitNote(0, { value: 150, level: 'critical' }, flow)).toEqual({ level: 'critical', past: true, text: 'past critical 150' })
  })
})

describe('alertsNear', () => {
  function alertAt(seconds: number): AlertDto {
    return { type: 'pressureHigh', severity: 'critical', deviceId: 'P-101A', timestamp: new Date(seconds * 1000).toISOString(), detail: `at ${seconds}` }
  }

  it('keeps the alerts raised during the stretch of time a point stands for, oldest first', () => {
    const alerts = [alertAt(13), alertAt(10), alertAt(11.9), alertAt(9.9), alertAt(12)]

    expect(alertsNear(alerts, 10_000, 2).map((alert) => alert.detail)).toEqual(['at 10', 'at 11.9'])
  })

  it('is empty when nothing was raised then', () => {
    expect(alertsNear([alertAt(1)], 10_000, 2)).toEqual([])
  })
})

describe('countByType', () => {
  function raised(type: AlertDto['type'], severity: AlertDto['severity']): AlertDto {
    return { type, severity, deviceId: 'P-101A', timestamp: '2026-01-01T00:00:00Z', detail: '' }
  }

  it('counts repeats of one kind of alert as one line, in the order each kind was first raised', () => {
    const alerts = [raised('trendWarning', 'warning'), raised('pressureHigh', 'critical'), raised('pressureHigh', 'critical')]

    expect(countByType(alerts)).toEqual([
      { type: 'trendWarning', severity: 'warning', count: 1 },
      { type: 'pressureHigh', severity: 'critical', count: 2 },
    ])
  })

  it('keeps the two severities of one kind apart', () => {
    const alerts = [raised('vibrationHigh', 'warning'), raised('vibrationHigh', 'critical')]

    expect(countByType(alerts)).toEqual([
      { type: 'vibrationHigh', severity: 'warning', count: 1 },
      { type: 'vibrationHigh', severity: 'critical', count: 1 },
    ])
  })
})
