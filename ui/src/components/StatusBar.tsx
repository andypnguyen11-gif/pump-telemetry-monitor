import type { ActiveAlertDto } from '../events'
import { alertSummary, runStatus, runStatusLabels, summaryText, type RunStatus } from '../status'

export type View = 'pipeline' | 'operations'

interface Props {
  view: View
  connected: boolean
  running: boolean
  consumerPaused: boolean
  activeAlerts: ActiveAlertDto[]
  /** Called when the alert summary is pressed, to bring the active alerts into view. */
  onShowAlerts: () => void
}

// Each state has its own shape as well as its own color, so the pill reads without color.
const runIcons: Record<RunStatus, string> = {
  live: '●',
  paused: '❙❙',
  stopped: '■',
  offline: '○',
}

/**
 * The bar across the top. It answers the first two questions anyone has, on either view and however far
 * the page is scrolled: is the pipeline running, and is anything wrong.
 */
export function StatusBar({ view, connected, running, consumerPaused, activeAlerts, onShowAlerts }: Props) {
  const status = runStatus({ connected, running, consumerPaused })
  const summary = alertSummary(activeAlerts)
  const level = summary.critical > 0 ? 'critical' : summary.warning > 0 ? 'warning' : 'clear'
  const text = summaryText(summary)

  return (
    <header className="app-bar">
      <div className="brand">
        <svg className="brand-mark" viewBox="0 0 24 24" aria-hidden="true">
          <rect width="24" height="24" rx="6" />
          <path d="M3.5 13h4l2-5.5 3.5 10 2.5-6.5 1.2 2h3.8" />
        </svg>
        <h1>Pump Telemetry Monitor</h1>
      </div>

      <nav className="views" aria-label="Views">
        <a href="#pipeline" aria-current={view === 'pipeline' ? 'page' : undefined}>
          Pipeline
        </a>
        <a href="#operations" aria-current={view === 'operations' ? 'page' : undefined}>
          Operations
        </a>
      </nav>

      <div className="app-status">
        <span className={`pill run-${status}`}>
          <span className="pill-icon" aria-hidden="true">
            {runIcons[status]}
          </span>
          {runStatusLabels[status]}
        </span>
        <button type="button" className={`pill alert-pill alert-pill-${level}`} onClick={onShowAlerts}>
          <span className="pill-icon" aria-hidden="true">
            {level === 'critical' ? '▲' : level === 'warning' ? '◆' : '✓'}
          </span>
          <span className="visually-hidden">Active alerts: </span>
          {text}
          {summary.unacknowledged > 0 && <span className="pill-note">{summary.unacknowledged} to acknowledge</span>}
        </button>
        {/* Said aloud when it changes. The pills above are the same words for the eye. */}
        <span className="visually-hidden" role="status">
          {runStatusLabels[status]}. Active alerts: {text}.
        </span>
      </div>
    </header>
  )
}
