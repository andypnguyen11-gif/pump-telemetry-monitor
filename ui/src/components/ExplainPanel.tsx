import { useEffect, useRef } from 'react'
import { explanations, type ComponentKey } from '../explanations'

interface Props {
  explainKey: ComponentKey
  onClose: () => void
}

export function ExplainPanel({ explainKey, onClose }: Props) {
  const { title, what, why, tryIt, source } = explanations[explainKey]
  const close = useRef<HTMLButtonElement>(null)

  // Opening moves the keyboard into the panel, and closing puts it back on the "?" that opened it.
  useEffect(() => {
    const opener = document.activeElement
    close.current?.focus()
    return () => {
      if (opener instanceof HTMLElement && opener.isConnected) {
        opener.focus()
      }
    }
  }, [])

  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      if (event.key === 'Escape') {
        onClose()
      }
    }
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [onClose])

  return (
    <aside className="explain-panel" aria-label={`About: ${title}`}>
      <header className="panel-header">
        <h2>{title}</h2>
        <button ref={close} type="button" onClick={onClose}>
          Close <span className="key-hint" aria-hidden="true">Esc</span>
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
