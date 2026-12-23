import type { ActiveAlertDto } from './events'

// What the header and the pump cards say at a glance. Each answer is worked out from state the page
// already has, so the summary cannot disagree with the panels it summarizes.

export type RunStatus = 'offline' | 'stopped' | 'paused' | 'live'

/** The one word for what the pipeline is doing. A host out of reach wins, because nothing else is known then. */
export function runStatus(state: { connected: boolean; running: boolean; consumerPaused: boolean }): RunStatus {
  if (!state.connected) {
    return 'offline'
  }

  if (!state.running) {
    return 'stopped'
  }

  return state.consumerPaused ? 'paused' : 'live'
}

export const runStatusLabels: Record<RunStatus, string> = {
  offline: 'Not connected',
  stopped: 'Stopped',
  paused: 'Paused',
  live: 'Live',
}

export interface AlertSummary {
  critical: number
  warning: number
  /** How many of the two together are still waiting for an operator. */
  unacknowledged: number
}

export function alertSummary(activeAlerts: ActiveAlertDto[]): AlertSummary {
  return {
    critical: activeAlerts.filter((alert) => alert.severity === 'critical').length,
    warning: activeAlerts.filter((alert) => alert.severity === 'warning').length,
    unacknowledged: activeAlerts.filter((alert) => !alert.acknowledged).length,
  }
}

/** The summary in words, most severe first, leaving out a severity nothing has. */
export function summaryText(summary: AlertSummary): string {
  const parts = [
    summary.critical > 0 ? `${summary.critical} critical` : '',
    summary.warning > 0 ? `${summary.warning} warning` : '',
  ].filter((part) => part !== '')

  return parts.length === 0 ? 'All clear' : parts.join(', ')
}

export type PumpStatus = 'normal' | 'warning' | 'critical'

/** A pump is as bad as its most severe active alert. Acknowledging does not make it better. */
export function pumpStatus(deviceId: string, activeAlerts: ActiveAlertDto[]): PumpStatus {
  const own = activeAlerts.filter((alert) => alert.deviceId === deviceId)
  if (own.length === 0) {
    return 'normal'
  }

  return own.some((alert) => alert.severity === 'critical') ? 'critical' : 'warning'
}
