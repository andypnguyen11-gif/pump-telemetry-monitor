import type { Limits } from '../events'
import type { PumpState } from '../state'
import { measures } from './chart'
import { headrooms, tightest } from './headroom'

/** A pump is drawn as close to a limit from here down. */
export const CLOSE_PERCENT = 15

function describe(percent: number): string {
  return percent <= 0 ? 'past its limit' : `${percent.toFixed(0)}%`
}

/** For each pump, how far each measurement is from its critical limit. The closest one is called out. */
export function HeadroomTable({ pumps, limits }: { pumps: PumpState[]; limits: Limits }) {
  return (
    <table className="headroom">
      <thead>
        <tr>
          <th scope="col">Pump</th>
          {measures.map((measure) => (
            <th key={measure.key} scope="col">
              {measure.label}
            </th>
          ))}
          <th scope="col">Closest to a limit</th>
        </tr>
      </thead>
      <tbody>
        {pumps.map((pump) => {
          const all = pump.lastReading === undefined ? [] : headrooms(pump.lastReading, limits)
          const closest = tightest(all)
          const closestMeasure = measures.find((measure) => measure.key === closest?.measure)
          return (
            <tr key={pump.deviceId}>
              <th scope="row">{pump.deviceId}</th>
              {measures.map((measure) => {
                const percent = all.find((headroom) => headroom.measure === measure.key)?.percent
                return (
                  <td key={measure.key}>
                    {percent === undefined ? (
                      <span className="muted">–</span>
                    ) : (
                      <span className="headroom-cell">
                        <span className="meter" aria-hidden="true">
                          <span className="meter-fill" style={{ width: `${Math.max(0, percent)}%` }} />
                        </span>
                        <span className="headroom-value">{describe(percent)}</span>
                      </span>
                    )}
                  </td>
                )
              })}
              <td>
                {closest === undefined || closestMeasure === undefined ? (
                  <span className="muted">no readings</span>
                ) : (
                  <>
                    {closest.percent <= 0 ? (
                      <span className="badge badge-critical">▲ past</span>
                    ) : closest.percent < CLOSE_PERCENT ? (
                      <span className="badge badge-warning">↗ close</span>
                    ) : null}{' '}
                    {closestMeasure.label}, {describe(closest.percent)}
                  </>
                )}
              </td>
            </tr>
          )
        })}
      </tbody>
    </table>
  )
}
