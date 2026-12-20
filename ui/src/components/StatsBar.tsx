import type { StatsDto } from '../events'

export function StatsBar({ stats }: { stats: StatsDto }) {
  const tiles: [string, number][] = [
    ['Readings processed', stats.readingsProcessed],
    ['Alerts raised', stats.alertsRaised],
    ['Readings dropped', stats.readingsDropped],
    ['Messages failed', stats.messagesFailed],
  ]

  return (
    <dl className="stats">
      {tiles.map(([label, value]) => (
        <div key={label} className="stat">
          <dt>{label}</dt>
          <dd className="figure">{value.toLocaleString('en-US')}</dd>
        </div>
      ))}
    </dl>
  )
}
