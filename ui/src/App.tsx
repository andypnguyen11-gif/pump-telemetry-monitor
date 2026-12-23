import { lazy, Suspense, useCallback, useEffect, useReducer, useRef, useState } from 'react'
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
import { StatusBar, type View } from './components/StatusBar'
import { StorageView } from './components/StorageView'
import type { ComponentKey } from './explanations'
import { OperationsView } from './operations/OperationsView'
import { initialState, reduce } from './state'
import { pumpStatus } from './status'

// Three.js is most of the page's weight, so it is fetched on its own and the panels do not wait for it.
const PlantView = lazy(() => import('./plant/PlantView'))

const ACTIVE_ALERTS_ID = 'active-alerts'

function scrollToActiveAlerts() {
  const reduced = window.matchMedia('(prefers-reduced-motion: reduce)').matches
  document.getElementById(ACTIVE_ALERTS_ID)?.scrollIntoView({ behavior: reduced ? 'auto' : 'smooth', block: 'center' })
}

/** An arrow between two stages. The dot runs along it once for each message the consumer handles. */
function Flow({ pulse }: { pulse: number }) {
  return (
    <div className="flow" aria-hidden="true">
      {pulse > 0 && <span key={pulse} className="flow-dot" />}
    </div>
  )
}

/** The view is kept in the address, so a link can open either one and Back moves between them. */
function viewFromAddress(): View {
  return window.location.hash === '#operations' ? 'operations' : 'pipeline'
}

export default function App() {
  const [state, dispatch] = useReducer(reduce, initialState)
  const [explaining, setExplaining] = useState<ComponentKey | null>(null)
  const [selectedPump, setSelectedPump] = useState<string | null>(null)
  const [view, setView] = useState<View>(viewFromAddress)
  // Set when the alert summary is pressed on the other view: the panel is scrolled to once it has been drawn.
  const scrollPending = useRef(false)

  useEffect(() => {
    const follow = () => setView(viewFromAddress())
    window.addEventListener('hashchange', follow)
    return () => window.removeEventListener('hashchange', follow)
  }, [])

  useEffect(() => connect(dispatch), [])
  useEffect(() => watchStorage(dispatch), [])

  useEffect(() => {
    if (scrollPending.current && view === 'pipeline') {
      scrollPending.current = false
      scrollToActiveAlerts()
    }
  }, [view])

  // Kept the same between draws, so the panel does not listen for Escape afresh on every event.
  const closeExplain = useCallback(() => setExplaining(null), [])

  const storage = state.storage?.enabled ? state.storage : undefined

  return (
    <div className={explaining === null ? 'page' : 'page explaining'}>
      <StatusBar
        view={view}
        connected={state.connected}
        running={state.running}
        consumerPaused={state.consumerPaused}
        activeAlerts={state.activeAlerts}
        onShowAlerts={() => {
          if (view === 'pipeline') {
            scrollToActiveAlerts()
          } else {
            scrollPending.current = true
            window.location.hash = '#pipeline'
          }
        }}
      />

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

      <p className="intro muted">
        {view === 'operations'
          ? 'How the pumps and the alerting have been doing over time. '
          : 'A live view of the real pipeline. Data flows from the pumps, through the channel and the consumer, to the alerts. '}
        Press “?” on any box to read what it does and why.
      </p>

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
                  status={pumpStatus(pump.deviceId, state.activeAlerts)}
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
              <Panel title="Totals" explainKey="stats" onExplain={setExplaining}>
                <StatsBar stats={state.stats} />
              </Panel>
            </div>

            <Flow pulse={state.handledCount} />

            <div className="right">
              <Panel title="Active alerts" explainKey="active" onExplain={setExplaining} id={ACTIVE_ALERTS_ID}>
                <ActiveAlerts alerts={state.activeAlerts} />
              </Panel>
              <Panel title="Detector state" explainKey="detector" onExplain={setExplaining}>
                <DetectorTable devices={state.detector} silenceTimeoutSeconds={state.silenceTimeoutSeconds} />
              </Panel>
              <Panel title="Alerts" explainKey="alerts" onExplain={setExplaining} className="alerts-panel">
                <AlertFeed alerts={state.alerts} />
              </Panel>
            </div>
          </main>

          <div className={storage === undefined ? 'bottom' : 'bottom bottom-with-storage'}>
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

      {explaining !== null && <ExplainPanel explainKey={explaining} onClose={closeExplain} />}
    </div>
  )
}
