import type { ReactNode } from 'react'
import type { ComponentKey } from '../explanations'

interface Props {
  title: string
  explainKey: ComponentKey
  onExplain: (key: ComponentKey) => void
  className?: string
  children: ReactNode
}

/** A titled box with a "?" button that opens the explanation for the component it shows. */
export function Panel({ title, explainKey, onExplain, className, children }: Props) {
  return (
    <section className={`panel ${className ?? ''}`}>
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
