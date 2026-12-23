import { requestFault } from '../api'
import { machineFaults } from './machineFaults'
import type { PumpState } from '../state'
import type { PumpStatus } from '../status'
import { useControl } from './useControl'

const WIDTH = 168
const HEIGHT = 44
const PAD = 4
// A healthy pump sits near 75 psi and a spike is 130, so this range shows both with room to spare.
const MIN_PSI = 40
const MAX_PSI = 140

// Each state has its own shape as well as its own color.
const statusLabels: Record<PumpStatus, { icon: string; text: string }> = {
  normal: { icon: '●', text: 'Normal' },
  warning: { icon: '◆', text: 'Warning' },
  critical: { icon: '▲', text: 'Critical' },
}

interface Props {
  pump: PumpState
  /** How bad the pump's active alerts are. */
  status: PumpStatus
  pressureThreshold: number
  running: boolean
  /** True when this is the pump the 3D view is looking at. */
  selected: boolean
}

function y(pressure: number): number {
  const clamped = Math.min(MAX_PSI, Math.max(MIN_PSI, pressure))
  return PAD + (HEIGHT - 2 * PAD) * (1 - (clamped - MIN_PSI) / (MAX_PSI - MIN_PSI))
}

export function PumpCard({ pump, status, pressureThreshold, running, selected }: Props) {
  const [error, run] = useControl()
  const reading = pump.lastReading
  const above = reading !== undefined && reading.pressure > pressureThreshold
  const step = (WIDTH - 2 * PAD) / 29
  const points = pump.pressures.map((pressure, index) => ({ x: PAD + index * step, y: y(pressure), pressure }))

  return (
    <article className={`pump-card pump-${status}${selected ? ' selected' : ''}`}>
      <div className="pump-head">
        <div className="pump-title">
          <h3>{pump.deviceId}</h3>
          {pump.name !== '' && <p className="pump-name">{pump.name}</p>}
        </div>
        {reading === undefined ? (
          <span className="state state-none">No readings</span>
        ) : (
          <span className={`state state-${status}`}>
            <span aria-hidden="true">{statusLabels[status].icon}</span> {statusLabels[status].text}
          </span>
        )}
      </div>
      <div className="pump-main">
        <p className="pump-pressure">
          <span className="figure">{reading === undefined ? '–' : reading.pressure.toFixed(1)}</span>{' '}
          <span className="unit">psi</span>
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
      </div>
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
        <div>
          <dt>Sequence</dt>
          <dd>{reading?.sequenceNumber ?? '–'}</dd>
        </div>
      </dl>
      <div className="button-row fault-row" role="group" aria-label={`Faults on one reading for ${pump.deviceId}`}>
        <span className="fault-label">One reading</span>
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
      <div className="button-row fault-row" role="group" aria-label={`Machine faults for ${pump.deviceId}`}>
        <span className="fault-label">Machine fault</span>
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
