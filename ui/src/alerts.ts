import type { ActiveAlertDto, AlertDto, AlertType } from './events'

// The badge's color is the alert's severity. The icon and the name say which kind of alert it is.
export const alertLabels: Record<AlertType, { text: string; icon: string }> = {
  pressureHigh: { text: 'PressureHigh', icon: '▲' },
  outOfOrder: { text: 'OutOfOrder', icon: '⇄' },
  deviceSilent: { text: 'DeviceSilent', icon: '●' },
  vibrationHigh: { text: 'VibrationHigh', icon: '≋' },
  temperatureHigh: { text: 'TemperatureHigh', icon: '♨' },
  flowLow: { text: 'FlowLow', icon: '▼' },
  trendWarning: { text: 'TrendWarning', icon: '↗' },
}

/** Critical before warning. Within a severity the host's order is kept, so rows do not jump about. */
export function sortBySeverity(alerts: ActiveAlertDto[]): ActiveAlertDto[] {
  return [...alerts].sort((a, b) => Number(b.severity === 'critical') - Number(a.severity === 'critical'))
}

/** Whether two alerts are the same one, as when an alert arrives both live and from the database. */
export function sameAlert(a: AlertDto, b: AlertDto): boolean {
  // The database keeps a time to the microsecond and the live event carries a little more, so the two
  // spellings of one moment differ. Compared as dates they agree.
  return (
    a.type === b.type &&
    a.deviceId === b.deviceId &&
    a.detail === b.detail &&
    Date.parse(a.timestamp) === Date.parse(b.timestamp)
  )
}
