interface Props {
  depth: number
  capacity: number
  dropped: number
}

export function ChannelView({ depth, capacity, dropped }: Props) {
  const full = capacity > 0 && depth >= capacity

  return (
    <div className="channel">
      <div
        className="meter"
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
      <p className="muted">Full mode: DropOldest</p>
      {/* The key restarts the flash each time the count changes. */}
      <p key={dropped} className={dropped > 0 ? 'dropped flash' : 'dropped'}>
        <span className="figure">{dropped}</span> readings dropped
      </p>
    </div>
  )
}
