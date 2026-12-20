import { requestFault } from '../api'
import type { PumpState } from '../state'
import { useControl } from './useControl'

const WIDTH = 168
const HEIGHT = 44
const PAD = 4
// Normal readings sit between 60 and 90 psi and a spike is 130, so this range shows both with room to spare.
const MIN_PSI = 40
const MAX_PSI = 140

interface Props {
  pump: PumpState
  pressureThreshold: number
  running: boolean
}

function y(pressure: number): number {
  const clamped = Math.min(MAX_PSI, Math.max(MIN_PSI, pressure))
  return PAD + (HEIGHT - 2 * PAD) * (1 - (clamped - MIN_PSI) / (MAX_PSI - MIN_PSI))
}

export function PumpCard({ pump, pressureThreshold, running }: Props) {
  const [error, run] = useControl()
  const reading = pump.lastReading
  const above = reading !== undefined && reading.pressure > pressureThreshold
  const step = (WIDTH - 2 * PAD) / 29
  const points = pump.pressures.map((pressure, index) => ({ x: PAD + index * step, y: y(pressure), pressure }))

  return (
    <article className="pump-card">
      <div className="pump-head">
        <h3>{pump.deviceId}</h3>
        <span className="muted">seq {reading?.sequenceNumber ?? '–'}</span>
      </div>
      <p className="pump-pressure">
        <span className="figure">{reading === undefined ? '–' : reading.pressure.toFixed(1)}</span> psi
        {above && <span className="badge badge-critical">▲ above {pressureThreshold}</span>}
      </p>
      <svg
        className="sparkline"
        viewBox={`0 0 ${WIDTH} ${HEIGHT}`}
        role="img"
        aria-label={`Last ${points.length} pressures for ${pump.deviceId}`}
      >
        <line className="threshold-line" x1={0} x2={WIDTH} y1={y(pressureThreshold)} y2={y(pressureThreshold)} />
        {points.length > 1 && <polyline className="series-line" points={points.map((p) => `${p.x},${p.y}`).join(' ')} />}
        {points.map((point, index) => (
          <g key={index}>
            {point.pressure > pressureThreshold && <circle className="spike-dot" cx={point.x} cy={point.y} r={4} />}
            {/* A full-height strip per reading, so the value can be read by hovering anywhere above or below it. */}
            <rect className="hit" x={point.x - step / 2} y={0} width={step} height={HEIGHT}>
              <title>{`${point.pressure.toFixed(1)} psi`}</title>
            </rect>
          </g>
        ))}
      </svg>
      <div className="button-row">
        <button type="button" disabled={!running} onClick={() => run(() => requestFault(pump.deviceId, 'spike'))}>
          Spike
        </button>
        <button type="button" disabled={!running} onClick={() => run(() => requestFault(pump.deviceId, 'swap'))}>
          Swap sequence
        </button>
        <button type="button" disabled={!running} onClick={() => run(() => requestFault(pump.deviceId, 'silence'))}>
          Go silent
        </button>
      </div>
      {error !== null && <p className="control-error">{error}</p>}
    </article>
  )
}
