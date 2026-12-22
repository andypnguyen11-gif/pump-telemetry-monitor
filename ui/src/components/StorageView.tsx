import type { StorageDto } from '../events'

/** What the host has written to its database, and what it could not. */
export function StorageView({ storage }: { storage: StorageDto }) {
  const tiles: [string, number][] = [
    ['Readings stored', storage.readingsWritten],
    ['Alerts stored', storage.alertsWritten],
    ['Rows not stored', storage.rowsDropped],
  ]

  return (
    <>
      <dl className="stats stats-three">
        {tiles.map(([label, value]) => (
          <div key={label} className="stat">
            <dt>{label}</dt>
            <dd className="figure">{value.toLocaleString('en-US')}</dd>
          </div>
        ))}
      </dl>
      <p className="muted storage-note">Counted since the host started, across runs.</p>
      {storage.lastError !== null && (
        <p className="storage-error" role="status">
          The last write failed: {storage.lastError}
        </p>
      )}
    </>
  )
}
