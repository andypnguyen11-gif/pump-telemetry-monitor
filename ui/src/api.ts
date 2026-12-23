import type { AlertDto, DashboardEvent, HistoryDto, InsightsDto, ServerState, StorageDto } from './events'
import type { Action } from './state'

const RETRY_MS = 2000
const STORAGE_POLL_MS = 3000
const UNREACHABLE = 'The dashboard host is not reachable'

/**
 * Opens the event stream and keeps it open. Each time the stream connects, the current settings are
 * loaded first, so the screen starts from a clean state. Returns a function that disconnects for good.
 */
export function connect(dispatch: (action: Action) => void): () => void {
  let source: EventSource | undefined
  let retry: ReturnType<typeof setTimeout> | undefined
  let closed = false

  const open = () => {
    source = new EventSource('/api/events')

    source.onopen = async () => {
      try {
        const response = await fetch('/api/state')
        if (response.ok && !closed) {
          dispatch({ type: 'server-state', state: (await response.json()) as ServerState })
        }

        // Alerts from before this page connected. With no database the host answers with an empty list.
        const history = await fetch('/api/alerts/recent?limit=50')
        if (history.ok && !closed) {
          dispatch({ type: 'alert-history', alerts: (await history.json()) as AlertDto[] })
        }
      } catch {
        // The stream's own error handler reports a host that has gone away.
      }
    }

    source.onmessage = (message) => dispatch(JSON.parse(message.data as string) as DashboardEvent)

    source.onerror = () => {
      dispatch({ type: 'disconnected' })

      // The browser retries a dropped stream by itself, but gives up when the host answers with an
      // error status, which is what the dev server's proxy returns while the host is down.
      if (source?.readyState === EventSource.CLOSED && !closed) {
        retry = setTimeout(open, RETRY_MS)
      }
    }
  }

  open()

  return () => {
    closed = true
    clearTimeout(retry)
    source?.close()
  }
}

/**
 * Asks the host about its database every few seconds. Storage is not part of the event stream because
 * it runs beside the pipeline, not in it. Returns a function that stops asking.
 */
export function watchStorage(dispatch: (action: Action) => void): () => void {
  const ask = async () => {
    try {
      const response = await fetch('/api/storage')
      if (response.ok) {
        dispatch({ type: 'storage', storage: (await response.json()) as StorageDto })
      }
    } catch {
      // The event stream's error handler reports a host that has gone away.
    }
  }

  void ask()
  const timer = setInterval(() => void ask(), STORAGE_POLL_MS)
  return () => clearInterval(timer)
}

/** Asks the host how the alerting has done, every few seconds. Returns a function that stops asking. */
export function watchInsights(dispatch: (action: Action) => void): () => void {
  const ask = async () => {
    try {
      const response = await fetch('/api/insights')
      if (response.ok) {
        dispatch({ type: 'insights', insights: (await response.json()) as InsightsDto })
      }
    } catch {
      // The event stream's error handler reports a host that has gone away.
    }
  }

  void ask()
  const timer = setInterval(() => void ask(), STORAGE_POLL_MS)
  return () => clearInterval(timer)
}

/**
 * Loads the stored readings and alerts of the last while, which is where the trend charts start from.
 * Returns a function that drops the answer if it has not arrived yet, for when the range changes again.
 */
export function loadHistory(minutes: number, dispatch: (action: Action) => void): () => void {
  let dropped = false

  void (async () => {
    try {
      const response = await fetch(`/api/history?minutes=${minutes}`)
      if (response.ok && !dropped) {
        dispatch({ type: 'history-loaded', minutes, history: (await response.json()) as HistoryDto })
      }
    } catch {
      // Without an answer the charts carry on with what the live stream gives them.
    }
  })()

  return () => {
    dropped = true
  }
}

/** Sends a control request. Resolves to null when it worked, or to a short reason when it did not. */
async function post(path: string, body?: unknown): Promise<string | null> {
  try {
    const response = await fetch(path, {
      method: 'POST',
      headers: body === undefined ? undefined : { 'Content-Type': 'application/json' },
      body: body === undefined ? undefined : JSON.stringify(body),
    })
    if (response.ok) {
      return null
    }

    // A reason from the host is one short line. Anything longer is the dev server's proxy error page.
    const reason = (await response.text()).trim()
    return reason !== '' && reason.length < 200 && response.status < 500 ? reason : UNREACHABLE
  } catch {
    return UNREACHABLE
  }
}

/** The names the host accepts for a fault. The last four are machine faults that unfold over time. */
export type FaultKind = 'spike' | 'swap' | 'silence' | 'bearing-wear' | 'cavitation' | 'blocked-discharge' | 'dry-run'

export function requestFault(deviceId: string, kind: FaultKind): Promise<string | null> {
  return post(`/api/devices/${encodeURIComponent(deviceId)}/faults/${kind}`)
}

export function acknowledgeAlert(deviceId: string, type: string): Promise<string | null> {
  return post(`/api/alerts/${encodeURIComponent(deviceId)}/${encodeURIComponent(type)}/ack`)
}

export function setConsumerDelay(milliseconds: number): Promise<string | null> {
  return post('/api/consumer/delay', { milliseconds })
}

export function pauseConsumer(): Promise<string | null> {
  return post('/api/consumer/pause')
}

export function resumeConsumer(): Promise<string | null> {
  return post('/api/consumer/resume')
}

export function stopRun(): Promise<string | null> {
  return post('/api/run/stop')
}

export function startRun(): Promise<string | null> {
  return post('/api/run/start')
}
