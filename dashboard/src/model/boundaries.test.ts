import { describe, expect, it } from 'vitest'
import { UNCLUSTERED, candidateOf, candidateOrder } from './boundaries'
import type { BoundaryReport, CandidateBoundary } from './types'

const candidate = (name: string, members: string[]): CandidateBoundary => ({
  id: `b_${name}`,
  name,
  confidence: 'medium',
  cohesion: 0.7,
  types: members.length,
  core: [],
  projects: [],
  namespaces: [],
  tables: [],
  sharedTables: [],
  dependsOn: [],
  usedBy: [],
  internal: { code: 1, data: 0, history: 0, total: 1 },
  external: { code: 0, data: 0, history: 0, total: 0 },
  members: members.map((id) => ({ id, name: id, kind: 'class' })),
})

const report = {
  candidates: [candidate('Billing', ['a', 'b']), candidate('Catalog', ['c'])],
  unclustered: [{ id: 'd', name: 'd', kind: 'class' }],
} as unknown as BoundaryReport

describe('candidateOf', () => {
  it('maps every member type to its candidate', () => {
    const map = candidateOf(report)
    expect(map.get('a')).toBe('Billing')
    expect(map.get('c')).toBe('Catalog')
    expect(map.get('d')).toBe(UNCLUSTERED)
    expect(map.has('x')).toBe(false)
  })

  it('orders candidates as listed, with unclustered types last', () => {
    expect([...candidateOrder(report)]).toEqual([['Billing', 0], ['Catalog', 1], [UNCLUSTERED, 2]])
  })
})
