import { useEffect, useRef, useState } from 'react'
import type { ActiveAlertDto } from '../events'
import type { PumpState } from '../state'
import { PlantScene } from './PlantScene'
import { pumpVisual } from './visuals'

interface Props {
  pumps: PumpState[]
  activeAlerts: ActiveAlertDto[]
  /** False when the run is stopped or the host is out of reach: the pumps are then drawn at rest. */
  live: boolean
  selected: string | null
  onSelect: (deviceId: string | null) => void
}

// What each moving part of the scene stands for.
const legend: [string, string][] = [
  ['Impeller', 'motor running'],
  ['Particles', 'flow'],
  ['Bearing glow', 'temperature'],
  ['Shaking', 'vibration'],
  ['Beacon', 'active alerts, flashing until acknowledged'],
]

/** Asks the browser for a WebGL context on a spare canvas, which is the only way to find out. */
function canDrawWebGl(): boolean {
  try {
    return document.createElement('canvas').getContext('webgl2') !== null
  } catch {
    return false
  }
}

/**
 * The pump hall in three dimensions. Everything that moves in it is driven by the same readings and
 * active alerts as the rest of the page, so it can show nothing the numbers do not say.
 */
export default function PlantView({ pumps, activeAlerts, live, selected, onSelect }: Props) {
  const container = useRef<HTMLDivElement>(null)
  const scene = useRef<PlantScene | null>(null)
  const select = useRef(onSelect)
  const [available] = useState(canDrawWebGl)

  useEffect(() => {
    select.current = onSelect
  }, [onSelect])

  // The scene is built once and lives as long as this component does.
  useEffect(() => {
    if (!available) {
      return
    }

    scene.current = new PlantScene(container.current!, {
      reducedMotion: window.matchMedia('(prefers-reduced-motion: reduce)').matches,
      onSelect: (deviceId) => select.current(deviceId),
    })

    return () => {
      scene.current?.dispose()
      scene.current = null
    }
  }, [available])

  useEffect(() => {
    scene.current?.update(
      pumps.map((pump) => ({
        deviceId: pump.deviceId,
        name: pump.name,
        visual: pumpVisual(pump.deviceId, live ? pump.lastReading : undefined, activeAlerts),
      })),
    )
  }, [pumps, activeAlerts, live])

  useEffect(() => {
    scene.current?.select(selected)
  }, [selected])

  // The rest of the page says everything the scene would.
  if (!available) {
    return <p className="muted">This browser cannot draw the 3D view. Everything it shows is also in the panels below.</p>
  }

  const focus = pumps.find((pump) => pump.deviceId === selected)
  const reading = focus?.lastReading

  return (
    <div className="plant">
      <div className="plant-stage">
        <div ref={container} className="plant-canvas" role="img" aria-label="A 3D view of the pumps, driven by their live readings" />

        {/* The same choice as clicking a pump in the scene, for a keyboard or a screen reader. */}
        <div className="plant-picker" role="group" aria-label="Look at one pump">
          <button type="button" aria-pressed={selected === null} onClick={() => onSelect(null)}>
            All pumps
          </button>
          {pumps.map((pump) => (
            <button key={pump.deviceId} type="button" aria-pressed={selected === pump.deviceId} onClick={() => onSelect(pump.deviceId)}>
              {pump.deviceId}
            </button>
          ))}
        </div>

        {focus !== undefined && (
          <div className="plant-readout" aria-live="off">
            <strong>{focus.deviceId}</strong> <span>{focus.name}</span>
            {reading === undefined ? (
              <p>No reading yet.</p>
            ) : (
              <dl>
                <dt>Pressure</dt>
                <dd>{reading.pressure.toFixed(1)} psi</dd>
                <dt>Flow</dt>
                <dd>{reading.flow.toFixed(0)} gpm</dd>
                <dt>Vibration</dt>
                <dd>{reading.vibration.toFixed(1)} mm/s</dd>
                <dt>Bearing</dt>
                <dd>{reading.temperature.toFixed(0)} °C</dd>
                <dt>Motor</dt>
                <dd>{reading.motorCurrent.toFixed(0)} A</dd>
              </dl>
            )}
          </div>
        )}
      </div>

      <ul className="plant-legend">
        {legend.map(([part, meaning]) => (
          <li key={part}>
            <strong>{part}</strong> {meaning}
          </li>
        ))}
        <li className="plant-hint">Drag to look around. Click a pump to look closer.</li>
      </ul>
    </div>
  )
}
