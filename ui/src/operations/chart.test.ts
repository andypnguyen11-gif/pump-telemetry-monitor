import { describe, expect, it } from 'vitest'
import type { HistoryPoint, Limits } from '../events'
import { domain, measures, nearest, path, scale, segments } from './chart'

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
