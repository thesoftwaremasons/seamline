import { describe, expect, it } from 'vitest'
import { GraphIndex } from './graph'
import type { GraphDocument, GraphEdge, GraphNode } from './types'

const node = (id: string, kind: GraphNode['kind'], parentId?: string): GraphNode => ({
  id, kind, key: id, name: id, parentId, locations: [], attributes: {},
})

const edge = (id: string, source: string, target: string, kind: GraphEdge['kind'] = 'calls'): GraphEdge => ({
  id, kind, source, target, resolution: 'resolved', confidence: 'certain', weight: 1, attributes: {}, occurrences: [],
})

const document: GraphDocument = {
  schema: 'urn:seamline:schema:graph:0.1.0',
  snapshot: { id: 's', root: '.' },
  nodes: [
    node('p1', 'project'), node('p2', 'project'),
    node('n1', 'namespace', 'p1'), node('n2', 'namespace', 'p2'),
    node('t1', 'class', 'n1'), node('t1x', 'class', 't1'), node('t2', 'class', 'n2'),
    node('m1', 'method', 't1x'), node('m2', 'method', 't2'),
  ],
  edges: [edge('e1', 'm1', 'm2'), edge('e2', 'm2', 't1'), edge('e3', 'm1', 't1', 'references')],
  evidence: [],
}

describe('GraphIndex', () => {
  const index = new GraphIndex(document)

  it('maps nested members to their top-level type', () => {
    expect(index.at('m1', 'type')).toBe('t1')
  })

  it('rolls edges up to a level and drops self loops', () => {
    const derived = index.derive('project')
    expect(derived.map((d) => `${d.source}>${d.target}`)).toEqual(['p1>p2', 'p2>p1'])
  })

  it('only shows top-level types at type level', () => {
    expect(index.visibleNodes('type').map((n) => n.id)).toEqual(['t1', 't2'])
  })
})
