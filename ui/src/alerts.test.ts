import { describe, expect, it } from 'vitest'
import type { ActiveAlertDto } from './events'
import { sortBySeverity } from './alerts'

const warning: ActiveAlertDto = { deviceId: 'P-101A', type: 'vibrationHigh', severity: 'warning', acknowledged: false }
const critical: ActiveAlertDto = { deviceId: 'P-201', type: 'flowLow', severity: 'critical', acknowledged: false }
const secondCritical: ActiveAlertDto = { deviceId: 'P-301', type: 'pressureHigh', severity: 'critical', acknowledged: true }

describe('sortBySeverity', () => {
  it('puts critical alerts before warnings and keeps the order within each', () => {
    expect(sortBySeverity([warning, critical, secondCritical])).toEqual([critical, secondCritical, warning])
  })

  it('does not change the list it is given', () => {
    const alerts = [warning, critical]

    sortBySeverity(alerts)

    expect(alerts).toEqual([warning, critical])
  })
})
