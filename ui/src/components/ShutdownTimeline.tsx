import { pauseConsumer, resumeConsumer, startRun, stopRun } from '../api'
import type { ShutdownStep } from '../events'
import { useControl } from './useControl'

const steps: [ShutdownStep, string][] = [
  ['cancelRequested', 'Cancel the token'],
  ['producersStopped', 'Pumps and watchdog stopped'],
  ['writerCompleted', 'Channel writer completed'],
  ['consumerDrained', 'Consumer drained the channel'],
]

interface Props {
  running: boolean
  paused: boolean
  connected: boolean
  done: ShutdownStep[]
  failure?: string
}

export function ShutdownTimeline({ running, paused, connected, done, failure }: Props) {
  const [error, run] = useControl()

  return (
    <div className="shutdown">
      <ol className="steps">
        {steps.map(([step, label], index) => {
          const reached = done.includes(step)
          return (
            <li key={step} className={reached ? 'step reached' : 'step'}>
              <span className="step-mark">{reached ? '✓' : index + 1}</span>
              <span>
                {label}
                <span className="visually-hidden">{reached ? ' (done)' : ' (not yet)'}</span>
              </span>
            </li>
          )
        })}
      </ol>
      <div className="button-row">
        {running ? (
          <>
            <button type="button" disabled={!connected} onClick={() => run(stopRun)}>
              Stop
            </button>
            <button
              type="button"
              disabled={!connected}
              aria-pressed={paused}
              onClick={() => run(paused ? resumeConsumer : pauseConsumer)}
            >
              {paused ? 'Resume' : 'Pause'}
            </button>
          </>
        ) : (
          <button type="button" disabled={!connected} onClick={() => run(startRun)}>
            Start
          </button>
        )}
        <span className="muted">{running ? (paused ? 'Paused' : 'Running') : 'Stopped'}</span>
      </div>
      {failure !== undefined && <p className="control-error">The run failed: {failure}</p>}
      {error !== null && <p className="control-error">{error}</p>}
    </div>
  )
}
