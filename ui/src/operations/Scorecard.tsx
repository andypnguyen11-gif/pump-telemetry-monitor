import type { InsightsDto } from '../events'

function seconds(value: number | null): string {
  return value === null ? '–' : `${value.toFixed(1)} s`
}

/** How the alerting has done since the host started: did the warnings come true, and how fast did people react. */
export function Scorecard({ insights }: { insights: InsightsDto | undefined }) {
  if (insights === undefined) {
    return <p className="muted">Waiting for the host.</p>
  }

  const settled = insights.trendHits + insights.trendMisses
  const waiting = insights.unacknowledgedCritical + insights.unacknowledgedWarning
  const tiles: { label: string; value: string; note: string; critical?: boolean }[] = [
    {
      label: 'Trend warnings that came true',
      value: settled === 0 ? '–' : `${insights.trendHits} of ${settled}`,
      note: insights.trendPending === 0 ? 'none open' : `${insights.trendPending} still open`,
    },
    {
      label: 'Average notice from a warning',
      value: seconds(insights.averageLeadSeconds),
      note: insights.lastLeadSeconds === null ? 'no warning has come true yet' : `last one ${seconds(insights.lastLeadSeconds)}`,
    },
    {
      label: 'Average time to acknowledge',
      value: seconds(insights.averageAcknowledgeSeconds),
      note: `${insights.acknowledged} acknowledged`,
    },
    {
      label: 'Waiting for an operator',
      value: String(waiting),
      note: `${insights.unacknowledgedCritical} critical, ${insights.unacknowledgedWarning} warning`,
      critical: insights.unacknowledgedCritical > 0,
    },
    {
      label: 'Average time in alert',
      value: seconds(insights.averageConditionSeconds),
      note: `${insights.conditionsEnded} cleared`,
    },
  ]

  return (
    <>
      <dl className="stats scorecard">
        {tiles.map((tile) => (
          <div key={tile.label} className="stat">
            <dt>{tile.label}</dt>
            <dd className="figure">
              {tile.value}
              {tile.critical && <span className="badge badge-critical">▲ critical</span>}
            </dd>
            <dd className="muted">{tile.note}</dd>
          </div>
        ))}
      </dl>
      <p className="muted storage-note">Counted since the host started, across runs.</p>
    </>
  )
}
