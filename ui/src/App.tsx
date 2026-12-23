import { lazy, Suspense, useEffect, useReducer, useState } from 'react'
import { connect, watchStorage } from './api'
import { ActiveAlerts } from './components/ActiveAlerts'
import { AlertFeed } from './components/AlertFeed'
import { ChannelView } from './components/ChannelView'
import { ConsumerView } from './components/ConsumerView'
import { DetectorTable } from './components/DetectorTable'
import { ExplainPanel } from './components/ExplainPanel'
import { Panel } from './components/Panel'
import { PumpCard } from './components/PumpCard'
import { ShutdownTimeline } from './components/ShutdownTimeline'
import { StatsBar } from './components/StatsBar'
import { StorageView } from './components/StorageView'
import type { ComponentKey } from './explanations'
import { OperationsView } from './operations/OperationsView'
import { initialState, reduce } from './state'

// Three.js is most of the page's weight, so it is fetched on its own and the panels do not wait for it.
const PlantView = lazy(() => import('./plant/PlantView'))

/** An arrow between two stages. The dot runs along it once for each message the consumer handles. */
function Flow({ pulse }: { pulse: number }) {
  return (
    <div className="flow" aria-hidden="true">
      {pulse > 0 && <span key={pulse} className="flow-dot" />}
    </div>
  )
}

type View = 'pipeline' | 'operations'

/** The view is kept in the address, so a link can open either one and Back moves between them. */
function viewFromAddress(): View {
  return window.location.hash === '#operations' ? 'operations' : 'pipeline'
}

export default function App() {
  const [state, dispatch] = useReducer(reduce, initialState)
  const [explaining, setExplaining] = useState<ComponentKey | null>(null)
  const [selectedPump, setSelectedPump] = useState<string | null>(null)
  const [view, setView] = useState<View>(viewFromAddress)

  useEffect(() => {
    const follow = () => setView(viewFromAddress())
    window.addEventListener('hashchange', follow)
    return () => window.removeEventListener('hashchange', follow)
  }, [])

  useEffect(() => connect(dispatch), [])
  useEffect(() => watchStorage(dispatch), [])

  const storage = state.storage?.enabled ? state.storage : undefined

  return (
    <div className={explaining === null ? 'page' : 'page explaining'}>
      <header className="page-header">
        <h1>Pump Telemetry Monitor</h1>
        <p className="muted">
          A live view of the real pipeline. Data flows from the pumps, through the channel and the consumer, to the alerts. Press “?” on any box to read what it does and why.
        </p>
        <nav className="views" aria-label="Views">
          <a href="#pipeline" aria-current={view === 'pipeline' ? 'page' : undefined}>
            Pipeline
          </a>
          <a href="#operations" aria-current={view === 'operations' ? 'page' : undefined}>
            Operations
          </a>
        </nav>
      </header>

      {!state.connected && (
        <p className="banner" role="status">
          Not connected to the host. Trying again every two seconds. Running it yourself? Start the host with:{' '}
          <code>dotnet run --project src/PumpTelemetry.Dashboard</code>
        </p>
      )}

      {state.demo && (
        <p className="notice" role="note">
          This is a shared public demo, and the controls are real. To keep it working for the next visitor, a paused
          consumer resumes after 30 seconds, a stopped run restarts after 15 seconds, and a slowed consumer returns to
          full speed after a minute.
        </p>
      )}

      {view === 'operations' ? (
        <OperationsView state={state} dispatch={dispatch} onExplain={setExplaining} />
      ) : (
        <>
        <Panel title="Pump hall" explainKey="plant" onExplain={setExplaining}>
          <Suspense fallback={<p className="muted plant-loading">Loading the 3D view.</p>}>
            <PlantView
              pumps={state.pumps}
              activeAlerts={state.activeAlerts}
              live={state.connected && state.running}
              selected={selectedPump}
              onSelect={setSelectedPump}
            />
          </Suspense>
        </Panel>

        <main className="pipeline">
          <Panel title="Producers" explainKey="pumps" onExplain={setExplaining} className="producers">
            {state.ingest === 'mqtt' && (
              <p className="muted ingest-note">
                These pumps run as a separate process. Their readings arrive through an MQTT broker.
              </p>
            )}
            {state.pumps.map((pump) => (
              <PumpCard
                key={pump.deviceId}
                pump={pump}
                pressureThreshold={state.pressureThreshold}
                running={state.running}
                selected={pump.deviceId === selectedPump}
              />
            ))}
            <article className="pump-card tick-card">
              <div className="pump-head">
                <h3>Silence watchdog</h3>
                <button type="button" className="explain-button" onClick={() => setExplaining('ticks')}>
                  ? <span className="visually-hidden">Explain the silence watchdog</span>
                </button>
              </div>
              <p className="muted">Writes one tick a second. Each tick makes the detector check for quiet devices.</p>
            </article>
          </Panel>

          <Flow pulse={state.handledCount} />

          <div className="middle">
            <Panel title="Channel" explainKey="channel" onExplain={setExplaining}>
              <ChannelView depth={state.channelDepth} capacity={state.capacity} dropped={state.stats.readingsDropped} />
            </Panel>
            <Panel title="Consumer" explainKey="consumer" onExplain={setExplaining}>
              <ConsumerView lastHandled={state.lastHandled} consumerDelayMs={state.consumerDelayMs} />
            </Panel>
          </div>

          <Flow pulse={state.handledCount} />

          <div className="right">
            <Panel title="Detector state" explainKey="detector" onExplain={setExplaining}>
              <DetectorTable devices={state.detector} silenceTimeoutSeconds={state.silenceTimeoutSeconds} />
            </Panel>
            <Panel title="Active alerts" explainKey="active" onExplain={setExplaining}>
              <ActiveAlerts alerts={state.activeAlerts} />
            </Panel>
            <Panel title="Alerts" explainKey="alerts" onExplain={setExplaining} className="alerts-panel">
              <AlertFeed alerts={state.alerts} />
            </Panel>
          </div>
        </main>

        <div className={storage === undefined ? 'bottom' : 'bottom bottom-with-storage'}>
          <Panel title="Totals" explainKey="stats" onExplain={setExplaining}>
            <StatsBar stats={state.stats} />
          </Panel>
          {storage !== undefined && (
            <Panel title="Storage" explainKey="storage" onExplain={setExplaining}>
              <StorageView storage={storage} />
            </Panel>
          )}
          <Panel title="Shutdown order" explainKey="shutdown" onExplain={setExplaining}>
            <ShutdownTimeline
              running={state.running}
              paused={state.consumerPaused}
              connected={state.connected}
              done={state.shutdownSteps}
              failure={state.failure}
            />
          </Panel>
        </div>
        </>
      )}

      {explaining !== null && <ExplainPanel explainKey={explaining} onClose={() => setExplaining(null)} />}
    </div>
  )
}
