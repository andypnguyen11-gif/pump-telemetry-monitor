import { explanations, type ComponentKey } from '../explanations'

interface Props {
  explainKey: ComponentKey
  onClose: () => void
}

export function ExplainPanel({ explainKey, onClose }: Props) {
  const { title, what, why, tryIt, source } = explanations[explainKey]

  return (
    <aside className="explain-panel" aria-label={`About: ${title}`}>
      <header className="panel-header">
        <h2>{title}</h2>
        <button type="button" onClick={onClose}>
          Close
        </button>
      </header>
      <h3>What it does</h3>
      <p>{what}</p>
      <h3>Why it is built this way</h3>
      <p>{why}</p>
      <h3>Try it</h3>
      <p>{tryIt}</p>
      <h3>Read the code</h3>
      <p>
        <code>{source}</code>
      </p>
    </aside>
  )
}
