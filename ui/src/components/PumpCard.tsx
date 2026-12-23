import { requestFault, type FaultKind } from '../api'
import type { PumpState } from '../state'
import { useControl } from './useControl'

const WIDTH = 168
const HEIGHT = 44
const PAD = 4
// A healthy pump sits near 75 psi and a spike is 130, so this range shows both with room to spare.
const MIN_PSI = 40
const MAX_PSI = 140

interface Props {
  pump: PumpState
  pressureThreshold: number
  running: boolean
  /** True when this is the pump the 3D view is looking at. */
  selected: boolean
}

// Machine faults unfold over most of a minute, where the three buttons above them act on one reading.
const machineFaults: { kind: FaultKind; label: string }[] = [
  { kind: 'bearing-wear', label: 'Bearing wear' },
  { kind: 'cavitation', label: 'Cavitation' },
  { kind: 'blocked-discharge', label: 'Blocked discharge' },
  { kind: 'dry-run', label: 'Dry run' },
]

function y(pressure: number): number {
  const clamped = Math.min(MAX_PSI, Math.max(MIN_PSI, pressure))
  return PAD + (HEIGHT - 2 * PAD) * (1 - (clamped - MIN_PSI) / (MAX_PSI - MIN_PSI))
}

export function PumpCard({ pump, pressureThreshold, running, selected }: Props) {
  const [error, run] = useControl()
  const reading = pump.lastReading
  const above = reading !== undefined && reading.pressure > pressureThreshold
  const step = (WIDTH - 2 * PAD) / 29
  const points = pump.pressures.map((pressure, index) => ({ x: PAD + index * step, y: y(pressure), pressure }))

  return (
    <article className={selected ? 'pump-card selected' : 'pump-card'}>
      <div className="pump-head">
        <h3>{pump.deviceId}</h3>
        <span className="muted">seq {reading?.sequenceNumber ?? '–'}</span>
      </div>
      {pump.name !== '' && <p className="pump-name">{pump.name}</p>}
      <p className="pump-pressure">
        <span className="figure">{reading === undefined ? '–' : reading.pressure.toFixed(1)}</span> psi
        {above && <span className="badge badge-critical">▲ above {pressureThreshold}</span>}
      </p>
      <dl className="pump-signals">
        <div>
          <dt>Flow</dt>
          <dd>{reading === undefined ? '–' : `${reading.flow.toFixed(0)} gpm`}</dd>
        </div>
        <div>
          <dt>Vibration</dt>
          <dd>{reading === undefined ? '–' : `${reading.vibration.toFixed(1)} mm/s`}</dd>
        </div>
        <div>
          <dt>Bearing</dt>
          <dd>{reading === undefined ? '–' : `${reading.temperature.toFixed(0)} °C`}</dd>
        </div>
        <div>
          <dt>Motor</dt>
          <dd>{reading === undefined ? '–' : `${reading.motorCurrent.toFixed(0)} A`}</dd>
        </div>
      </dl>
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
      <div className="button-row" role="group" aria-label={`Machine faults for ${pump.deviceId}`}>
        {machineFaults.map((fault) => (
          <button
            key={fault.kind}
            type="button"
            disabled={!running}
            onClick={() => run(() => requestFault(pump.deviceId, fault.kind))}
          >
            {fault.label}
          </button>
        ))}
      </div>
      {error !== null && <p className="control-error">{error}</p>}
    </article>
  )
}
