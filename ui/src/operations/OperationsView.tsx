import { useEffect, useMemo, type Dispatch } from 'react'
import { loadHistory, requestFault, watchInsights } from '../api'
import { Panel } from '../components/Panel'
import { machineFaults } from '../components/machineFaults'
import { useControl } from '../components/useControl'
import type { AlertDto } from '../events'
import type { ComponentKey } from '../explanations'
import type { Action, ScreenState } from '../state'
import { measures } from './chart'
import { HeadroomTable } from './HeadroomTable'
import { measureOf, RANGES } from './history'
import { Scorecard } from './Scorecard'
import { TrendChart } from './TrendChart'

interface Props {
  state: ScreenState
  dispatch: Dispatch<Action>
  onExplain: (key: ComponentKey) => void
}

function rangeLabel(minutes: number): string {
  return minutes < 60 ? `${minutes} min` : `${minutes / 60} h`
}

/** The second view: how the pumps and the alerting are doing over time, where the first shows one message at a time. */
export function OperationsView({ state, dispatch, onExplain }: Props) {
  const [error, run] = useControl()
  const { history } = state

  useEffect(() => watchInsights(dispatch), [dispatch])

  // Asked again whenever the stream reconnects, because the host may have been restarted in between.
  useEffect(
    () => (state.connected ? loadHistory(history.minutes, dispatch) : undefined),
    [state.connected, history.minutes, dispatch],
  )

  // Sorted out once per change to the alerts, so each chart is handed the same list until its alerts change.
  const marks = useMemo(() => {
    const byChart = new Map<string, AlertDto[]>()
    for (const alert of history.alerts) {
      const measure = measureOf(alert)
      if (measure !== null) {
        const key = `${alert.deviceId} ${measure}`
        byChart.set(key, [...(byChart.get(key) ?? []), alert])
      }
    }

    return byChart
  }, [history.alerts])

  const to = history.latest
  const from = to - history.minutes * 60_000

  return (
    <div className="operations">
      <Panel title="Alert scorecard" explainKey="scorecard" onExplain={onExplain}>
        <Scorecard insights={state.insights} />
      </Panel>

      <Panel title="Headroom" explainKey="headroom" onExplain={onExplain}>
        <HeadroomTable pumps={state.pumps} limits={state.limits} />
      </Panel>

      <Panel title="Trends" explainKey="trends" onExplain={onExplain}>
        <div className="trend-controls">
          <div className="button-row" role="group" aria-label="Time span">
            {RANGES.map((minutes) => (
              <button
                key={minutes}
                type="button"
                aria-pressed={minutes === history.minutes}
                onClick={() => dispatch({ type: 'history-range', minutes })}
              >
                Last {rangeLabel(minutes)}
              </button>
            ))}
          </div>
          <p className="muted">
            Each point is the worst value of {history.bucketSeconds} s.{' '}
            {history.stored
              ? 'Earlier readings come from the database.'
              : 'The host has no database, so the charts start when this page was opened.'}
          </p>
        </div>
        {error !== null && <p className="control-error">{error}</p>}

        {state.pumps.map((pump) => (
          <section key={pump.deviceId} className="trend-pump" aria-label={`Trends for ${pump.deviceId}`}>
            <header className="trend-pump-head">
              <h3>
                {pump.deviceId} {pump.name !== '' && <span className="pump-name">{pump.name}</span>}
              </h3>
              <div className="button-row">
                {machineFaults.map((fault) => (
                  <button
                    key={fault.kind}
                    type="button"
                    disabled={!state.running}
                    onClick={() => run(() => requestFault(pump.deviceId, fault.kind))}
                  >
                    {fault.label}
                  </button>
                ))}
              </div>
            </header>
            <div className="trend-grid">
              {measures.map((measure) => (
                <TrendChart
                  key={measure.key}
                  pumpId={pump.deviceId}
                  measure={measure}
                  points={history.series[pump.deviceId] ?? EMPTY}
                  limits={state.limits}
                  alerts={marks.get(`${pump.deviceId} ${measure.key}`) ?? EMPTY}
                  from={from}
                  to={to}
                  bucketSeconds={history.bucketSeconds}
                />
              ))}
            </div>
          </section>
        ))}
      </Panel>
    </div>
  )
}

const EMPTY: never[] = []
