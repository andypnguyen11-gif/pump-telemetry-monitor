import { alertLabels, sortBySeverity } from '../alerts'
import { acknowledgeAlert } from '../api'
import type { ActiveAlertDto } from '../events'
import { useControl } from './useControl'

/** The conditions that hold right now, most severe first, each with a way to acknowledge it. */
export function ActiveAlerts({ alerts }: { alerts: ActiveAlertDto[] }) {
  const [error, run] = useControl()

  if (alerts.length === 0) {
    return <p className="empty-ok">Nothing is active. Every pump is inside its limits.</p>
  }

  return (
    <>
      <ul className="active-alerts">
        {sortBySeverity(alerts).map((alert) => {
          const label = alertLabels[alert.type]
          return (
            <li key={`${alert.deviceId} ${alert.type}`} className={alert.acknowledged ? 'acknowledged' : `unacknowledged-${alert.severity}`}>
              <span className={`badge badge-${alert.severity}`}>
                {label.icon} {alert.severity}
              </span>
              <span className="alert-device">{alert.deviceId}</span>
              <span className="active-type">{label.text}</span>
              {alert.acknowledged ? (
                <span className="muted">acknowledged</span>
              ) : (
                <button type="button" onClick={() => run(() => acknowledgeAlert(alert.deviceId, alert.type))}>
                  Acknowledge
                </button>
              )}
            </li>
          )
        })}
      </ul>
      {error !== null && <p className="control-error">{error}</p>}
    </>
  )
}
