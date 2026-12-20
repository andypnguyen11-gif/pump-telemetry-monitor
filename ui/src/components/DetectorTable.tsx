import type { DeviceDto } from '../events'

interface Props {
  devices: DeviceDto[]
  silenceTimeoutSeconds: number
}

export function DetectorTable({ devices, silenceTimeoutSeconds }: Props) {
  if (devices.length === 0) {
    return <p className="muted">No device has sent a reading yet. A device is only tracked once it has.</p>
  }

  return (
    <table className="detector">
      <thead>
        <tr>
          <th scope="col">Device</th>
          <th scope="col" className="number">
            Highest seq
          </th>
          <th scope="col" className="number">
            Quiet for
          </th>
          <th scope="col">Silence alert</th>
        </tr>
      </thead>
      <tbody>
        {devices.map((device) => (
          <tr key={device.deviceId} className={device.quietSeconds > silenceTimeoutSeconds ? 'quiet' : undefined}>
            <th scope="row">{device.deviceId}</th>
            <td className="number">{device.highestSequence}</td>
            <td className="number">{device.quietSeconds.toFixed(1)} s</td>
            <td>{device.silenceAlerted ? <span className="badge badge-serious">● raised</span> : <span className="muted">no</span>}</td>
          </tr>
        ))}
      </tbody>
    </table>
  )
}
