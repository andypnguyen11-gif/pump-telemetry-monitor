import type { ReactNode } from 'react'
import type { ComponentKey } from '../explanations'

interface Props {
  title: string
  explainKey: ComponentKey
  onExplain: (key: ComponentKey) => void
  className?: string
  /** Set on a panel that something else on the page scrolls to. */
  id?: string
  children: ReactNode
}

/** A titled box with a "?" button that opens the explanation for the component it shows. */
export function Panel({ title, explainKey, onExplain, className, id, children }: Props) {
  return (
    <section id={id} className={`panel ${className ?? ''}`}>
      <header className="panel-header">
        <h2>{title}</h2>
        <button type="button" className="explain-button" onClick={() => onExplain(explainKey)}>
          ? <span className="visually-hidden">Explain {title}</span>
        </button>
      </header>
      {children}
    </section>
  )
}
