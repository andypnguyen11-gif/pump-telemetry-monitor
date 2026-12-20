import { useState } from 'react'
import { setConsumerDelay } from '../api'
import type { ScreenState } from '../state'
import { useControl } from './useControl'

interface Props {
  lastHandled: ScreenState['lastHandled']
  consumerDelayMs: number
}

function formatWait(milliseconds: number): string {
  return milliseconds >= 1000 ? `${(milliseconds / 1000).toFixed(1)} s` : `${Math.round(milliseconds)} ms`
}

export function ConsumerView({ lastHandled, consumerDelayMs }: Props) {
  const [error, run] = useControl()
  // While a change is on its way to the host the slider shows what was chosen, then follows the host again.
  const [draft, setDraft] = useState<number | null>(null)
  const delay = draft ?? consumerDelayMs

  const change = (milliseconds: number) => {
    setDraft(milliseconds)
    run(async () => {
      const result = await setConsumerDelay(milliseconds)
      setDraft(null)
      return result
    })
  }

  return (
    <div className="consumer">
      <p>
        {lastHandled === undefined
          ? 'Nothing handled yet'
          : lastHandled.kind === 'tick'
            ? 'Handled a tick'
            : `Handled a reading from ${lastHandled.deviceId}`}
      </p>
      <p className="muted">
        waited <span className="figure-small">{lastHandled === undefined ? '–' : formatWait(lastHandled.waitedMs)}</span> in
        the channel
      </p>
      <label className="slider">
        <span>
          Delay per message: <strong>{delay} ms</strong>
        </span>
        <input
          type="range"
          min={0}
          max={2000}
          step={100}
          value={delay}
          onChange={(event) => change(Number(event.target.value))}
        />
      </label>
      {error !== null && <p className="control-error">{error}</p>}
    </div>
  )
}
