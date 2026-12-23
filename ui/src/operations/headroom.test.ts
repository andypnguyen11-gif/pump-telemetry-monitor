import { describe, expect, it } from 'vitest'
import type { Limits, ReadingDto } from '../events'
import { headroomLevel, headrooms, over, tightest, under } from './headroom'

const limits: Limits = {
  pressure: 100,
  vibrationWarning: 2.8,
  vibrationCritical: 7.1,
  temperatureWarning: 80,
  temperatureCritical: 95,
  flowLow: 150,
}

const reading: ReadingDto = {
  deviceId: 'P-101',
  timestamp: '2026-01-01T00:00:00Z',
  pressure: 75,
  temperature: 57,
  flow: 300,
  vibration: 1.42,
  motorCurrent: 42,
  sequenceNumber: 1,
}

describe('headroom', () => {
  it.each([
    [75, 100, 25],
    [100, 100, 0],
    [130, 100, -30],
    [-500, 100, 100],
    [900, 100, -100],
  ])('%d under a limit of %d has %d%% left', (value, limit, expected) => {
    expect(under(value, limit)).toBe(expected)
  })

  it.each([
    [180, 150, 20],
    [150, 150, 0],
    [75, 150, -50],
    [400, 150, 100],
  ])('%d over a limit of %d has %d%% left', (value, limit, expected) => {
    expect(over(value, limit)).toBe(expected)
  })

  it('measures a reading against each critical limit, which is what the host\'s metric reports too', () => {
    const all = headrooms(reading, limits).map(({ measure, percent }) => [measure, Number(percent.toFixed(9))])

    expect(all).toEqual([
      ['pressure', 25],
      ['vibration', 80],
      ['temperature', 40],
      ['flow', 100],
    ])
  })

  it('the tightest is the one with the least left', () => {
    expect(tightest(headrooms({ ...reading, flow: 165 }, limits))).toEqual({ measure: 'flow', percent: 10 })
  })

  it('the first one wins a tie', () => {
    expect(
      tightest([
        { measure: 'vibration', percent: 30 },
        { measure: 'flow', percent: 30 },
      ]),
    ).toEqual({ measure: 'vibration', percent: 30 })
  })

  it('there is no tightest of nothing', () => {
    expect(tightest([])).toBeUndefined()
  })
})

describe('headroomLevel', () => {
  it('is past at the limit and beyond it', () => {
    expect(headroomLevel(0)).toBe('past')
    expect(headroomLevel(-12)).toBe('past')
  })

  it('is close under 15%', () => {
    expect(headroomLevel(0.1)).toBe('close')
    expect(headroomLevel(14.9)).toBe('close')
  })

  it('is ok from 15% up', () => {
    expect(headroomLevel(15)).toBe('ok')
    expect(headroomLevel(100)).toBe('ok')
  })
})
