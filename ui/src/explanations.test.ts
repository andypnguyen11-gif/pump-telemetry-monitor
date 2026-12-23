import { existsSync } from 'node:fs'
import { resolve } from 'node:path'
import { describe, expect, it } from 'vitest'
import { explanations, type ComponentKey } from './explanations'

const keys: ComponentKey[] = [
  'plant',
  'pumps',
  'ticks',
  'channel',
  'consumer',
  'detector',
  'active',
  'alerts',
  'stats',
  'storage',
  'shutdown',
  'scorecard',
  'headroom',
  'trends',
]
const repositoryRoot = resolve(import.meta.dirname, '../..')

describe('explanations', () => {
  it.each(keys)('%s has a complete explanation', (key) => {
    const { title, what, why, tryIt, source } = explanations[key]

    for (const field of [title, what, why, tryIt, source]) {
      expect(field.trim()).not.toBe('')
    }
  })

  it.each(keys)('%s points at a source file that exists', (key) => {
    expect(existsSync(resolve(repositoryRoot, explanations[key].source))).toBe(true)
  })

  it('covers exactly the fourteen components', () => {
    expect(Object.keys(explanations).sort()).toEqual([...keys].sort())
  })
})
