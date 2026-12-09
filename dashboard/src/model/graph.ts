import type { EdgeKind, GraphDocument, GraphEdge, GraphNode, NodeKind } from './types'

export type Level = 'project' | 'namespace' | 'type'

export interface DerivedEdge {
  source: string
  target: string
  weight: number
  kinds: EdgeKind[]
  edgeIds: string[]
}

const structural: ReadonlySet<EdgeKind> = new Set(['references', 'inherits', 'implements', 'calls'])
const typeKinds: ReadonlySet<NodeKind> = new Set(['class', 'interface'])

export class GraphIndex {
  readonly nodes = new Map<string, GraphNode>()
  readonly edges = new Map<string, GraphEdge>()
  private readonly levelCache = new Map<string, string | null>()

  readonly document: GraphDocument

  constructor(document: GraphDocument) {
    this.document = document
    for (const node of document.nodes) this.nodes.set(node.id, node)
    for (const edge of document.edges) this.edges.set(edge.id, edge)
  }

  ancestors(id: string): GraphNode[] {
    const result: GraphNode[] = []
    let current = this.nodes.get(id)
    while (current?.parentId) {
      const parent = this.nodes.get(current.parentId)
      if (!parent) break
      result.push(parent)
      current = parent
    }
    return result
  }

  project(id: string): GraphNode | undefined {
    const node = this.nodes.get(id)
    if (node?.kind === 'project') return node
    return this.ancestors(id).find((a) => a.kind === 'project')
  }

  at(id: string, level: Level): string | null {
    const cacheKey = `${level}\n${id}`
    const cached = this.levelCache.get(cacheKey)
    if (cached !== undefined) return cached
    const node = this.nodes.get(id)
    let result: string | null = null
    if (node) {
      const chain = [node, ...this.ancestors(id)]
      if (level === 'type') {
        const types = chain.filter((n) => typeKinds.has(n.kind))
        result = types.length > 0 ? types[types.length - 1].id : null
      } else {
        result = chain.find((n) => n.kind === level)?.id ?? null
      }
    }
    this.levelCache.set(cacheKey, result)
    return result
  }

  derive(level: Level): DerivedEdge[] {
    const grouped = new Map<string, DerivedEdge>()
    for (const edge of this.document.edges) {
      const include = level === 'project' ? edge.kind === 'depends_on' || structural.has(edge.kind) : structural.has(edge.kind)
      if (!include || edge.resolution !== 'resolved') continue
      const source = this.at(edge.source, level)
      const target = this.at(edge.target, level)
      if (!source || !target || source === target) continue
      const key = `${source}\n${target}`
      let derived = grouped.get(key)
      if (!derived) {
        derived = { source, target, weight: 0, kinds: [], edgeIds: [] }
        grouped.set(key, derived)
      }
      derived.weight += edge.weight
      derived.edgeIds.push(edge.id)
      if (!derived.kinds.includes(edge.kind)) derived.kinds.push(edge.kind)
    }
    return [...grouped.values()].sort((a, b) => (a.source + a.target).localeCompare(b.source + b.target))
  }

  visibleNodes(level: Level): GraphNode[] {
    return this.document.nodes
      .filter((n) => (level === 'type' ? typeKinds.has(n.kind) && this.at(n.id, 'type') === n.id : n.kind === level))
      .sort((a, b) => a.name.localeCompare(b.name))
  }
}

export function levelFor(ruleId: string): Level {
  if (ruleId === 'SL-CYCLE-001') return 'namespace'
  if (ruleId === 'SL-CYCLE-002' || ruleId.startsWith('SL-EXT') || ruleId === 'SL-DYN-001') return 'type'
  return 'project'
}
