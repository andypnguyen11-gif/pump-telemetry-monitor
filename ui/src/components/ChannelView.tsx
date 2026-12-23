import { isChannelFull } from '../state'

interface Props {
  depth: number
  capacity: number
  dropped: number
}

export function ChannelView({ depth, capacity, dropped }: Props) {
  const full = isChannelFull(depth, capacity)

  return (
    <div className="channel">
      <div
        className={full ? 'meter meter-close' : 'meter'}
        role="meter"
        aria-label="Messages waiting in the channel"
        aria-valuemin={0}
        aria-valuemax={capacity}
        aria-valuenow={depth}
      >
        <div className="meter-fill" style={{ width: `${capacity === 0 ? 0 : Math.min(100, (depth / capacity) * 100)}%` }} />
      </div>
      <p>
        <span className="figure">{depth}</span> / {capacity} waiting
        {full && <span className="badge badge-warning">■ full</span>}
      </p>
      <p className="muted">
        Full mode: DropOldest
        {full && '. The count is taken just after the consumer removes a message, so a full channel reads one less than its capacity.'}
      </p>
      {/* The key restarts the flash each time the count changes. */}
      <p key={dropped} className={dropped > 0 ? 'dropped flash' : 'dropped'}>
        <span className="figure">{dropped}</span> readings dropped
      </p>
    </div>
  )
}
