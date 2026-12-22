import type { AlertType } from '../events'
import { isSeverePressure, type ScreenAlert } from '../state'

const labels: Record<AlertType, { text: string; icon: string; badge: string }> = {
  pressureHigh: { text: 'PressureHigh', icon: '▲', badge: 'badge-critical' },
  outOfOrder: { text: 'OutOfOrder', icon: '⇄', badge: 'badge-warning' },
  deviceSilent: { text: 'DeviceSilent', icon: '●', badge: 'badge-serious' },
}

/** The time of day in UTC, the same way the console app prints it. */
function time(timestamp: string): string {
  return new Date(timestamp).toISOString().slice(11, 23)
}

export function AlertFeed({ alerts }: { alerts: ScreenAlert[] }) {
  if (alerts.length === 0) {
    return <p className="muted">No alerts yet.</p>
  }

  return (
    <ol className="alert-feed">
      {alerts.map((alert, index) => {
        const label = labels[alert.type]
        return (
          // Alerts are only ever added at the front, so counting from the end gives each one a stable key.
          <li
            key={alerts.length - index}
            className={[isSeverePressure(alert) ? 'alert-severe' : '', alert.earlier ? 'alert-earlier' : ''].join(' ').trim()}
            title={alert.earlier ? 'Raised before this page connected, read back from the database' : undefined}
          >
            <span className="muted mono">{time(alert.timestamp)}</span>
            <span className={`badge ${label.badge}`}>
              {label.icon} {label.text}
            </span>
            <span className="alert-device">{alert.deviceId}</span>
            <span className="alert-detail">{alert.detail}</span>
          </li>
        )
      })}
    </ol>
  )
}
