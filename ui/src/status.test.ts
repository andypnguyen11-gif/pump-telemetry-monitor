import { describe, expect, it } from 'vitest'
import type { ActiveAlertDto } from './events'
import { alertSummary, pumpStatus, runStatus, summaryText } from './status'

function active(deviceId: string, severity: 'warning' | 'critical', acknowledged = false): ActiveAlertDto {
  return { deviceId, type: severity === 'critical' ? 'pressureHigh' : 'outOfOrder', severity, acknowledged }
}

describe('runStatus', () => {
  it('is offline when the host is out of reach, whatever it last said', () => {
    expect(runStatus({ connected: false, running: true, consumerPaused: true })).toBe('offline')
  })

  it('is stopped when the run has ended', () => {
    expect(runStatus({ connected: true, running: false, consumerPaused: false })).toBe('stopped')
  })

  it('is paused while the consumer is held', () => {
    expect(runStatus({ connected: true, running: true, consumerPaused: true })).toBe('paused')
  })

  it('is live otherwise', () => {
    expect(runStatus({ connected: true, running: true, consumerPaused: false })).toBe('live')
  })
})

describe('alertSummary', () => {
  it('counts nothing when nothing is active', () => {
    expect(alertSummary([])).toEqual({ critical: 0, warning: 0, unacknowledged: 0 })
  })

  it('counts each severity, and separately the ones nobody has acknowledged', () => {
    const alerts = [active('P-101A', 'critical'), active('P-101A', 'warning', true), active('P-201', 'critical', true), active('P-301', 'warning')]

    expect(alertSummary(alerts)).toEqual({ critical: 2, warning: 2, unacknowledged: 2 })
  })
})

describe('summaryText', () => {
  it('says all clear when nothing is active', () => {
    expect(summaryText({ critical: 0, warning: 0, unacknowledged: 0 })).toBe('All clear')
  })

  it('names only the severities that are present', () => {
    expect(summaryText({ critical: 2, warning: 0, unacknowledged: 2 })).toBe('2 critical')
    expect(summaryText({ critical: 0, warning: 1, unacknowledged: 0 })).toBe('1 warning')
  })

  it('puts critical first', () => {
    expect(summaryText({ critical: 1, warning: 3, unacknowledged: 0 })).toBe('1 critical, 3 warning')
  })
})

describe('pumpStatus', () => {
  it('is normal for a pump with no active alert, even when another pump has one', () => {
    expect(pumpStatus('P-101A', [active('P-201', 'critical')])).toBe('normal')
  })

  it('is warning for a pump whose alerts are all warnings', () => {
    expect(pumpStatus('P-101A', [active('P-101A', 'warning')])).toBe('warning')
  })

  it('is critical when any of its alerts is, acknowledged or not', () => {
    expect(pumpStatus('P-101A', [active('P-101A', 'warning'), active('P-101A', 'critical', true)])).toBe('critical')
  })
})
