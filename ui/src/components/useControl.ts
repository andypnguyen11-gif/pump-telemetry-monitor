import { useState } from 'react'

/**
 * Runs a control request and keeps the reason if it failed, so the control can show it beside itself.
 * The reason is cleared by the next request.
 */
export function useControl(): [string | null, (request: () => Promise<string | null>) => void] {
  const [error, setError] = useState<string | null>(null)

  const run = (request: () => Promise<string | null>) => {
    setError(null)
    void request().then(setError)
  }

  return [error, run]
}
