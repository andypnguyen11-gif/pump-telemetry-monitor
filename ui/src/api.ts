import type { DashboardEvent, ServerState } from './events'
import type { Action } from './state'

const RETRY_MS = 2000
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

export function requestFault(deviceId: string, kind: 'spike' | 'swap' | 'silence'): Promise<string | null> {
  return post(`/api/devices/${encodeURIComponent(deviceId)}/faults/${kind}`)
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
