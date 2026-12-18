export type NodeKind =
  | 'workspace' | 'solution' | 'project' | 'assembly' | 'namespace' | 'class' | 'interface'
  | 'method' | 'external_dependency' | 'unresolved_symbol' | 'table'

export type EdgeKind = 'depends_on' | 'references' | 'inherits' | 'implements' | 'calls' | 'reads' | 'writes'

export type Confidence = 'unknown' | 'low' | 'medium' | 'high' | 'certain' | 'asserted'

export type Severity = 'info' | 'minor' | 'major' | 'critical'

export interface SourceLocation {
  file: string
  startLine: number
  startColumn: number
  endLine: number
  endColumn: number
}

export interface GraphNode {
  id: string
  kind: NodeKind
  subkind?: string
  key: string
  name: string
  parentId?: string
  locations: SourceLocation[]
  attributes: Record<string, unknown>
}

export interface CallContext {
  loopDepth: number
  loopKinds: string[]
  transactionScope?: string
}

export interface Occurrence {
  location?: SourceLocation
  evidence: string
  context?: CallContext
}

export interface GraphEdge {
  id: string
  kind: EdgeKind
  source: string
  target: string
  resolution: 'resolved' | 'ambiguous' | 'unresolved'
  unresolvedReason?: string
  confidence: Confidence
  weight: number
  attributes: Record<string, unknown>
  occurrences: Occurrence[]
}

export interface Evidence {
  id: string
  category: string
  method: string
  location?: SourceLocation
  subject: string
}

export interface GraphDocument {
  schema: string
  snapshot: { id: string; root: string }
  nodes: GraphNode[]
  edges: GraphEdge[]
  evidence: Evidence[]
}

export interface Finding {
  id: string
  ruleId: string
  title: string
  category: string
  severity: Severity
  confidence: Confidence
  subjects: { nodes: string[]; edges: string[] }
  evidence: string[]
  message: string
  explanation: string
  metrics: Record<string, number>
  limitations: string[]
  assumptions: string[]
  remediation?: string
}

export interface FindingsDocument {
  snapshotId: string
  findings: Finding[]
}

export interface Coverage {
  snapshotId: string
  mode: 'safe' | 'trusted'
  projects: { total: number; loaded: number; failed: { project: string; reason: string }[] }
  documents: { total: number; analyzed: number; generated: number }
  compilationErrors: number
  references: { total: number; resolved: number; unresolved: number; resolvedRatio: number; unresolvedByReason: Record<string, number> }
  limitations: string[]
}

export interface ComponentMetrics {
  id: string
  name: string
  afferentCoupling: number
  efferentCoupling: number
  instability: number
  abstractness: number
  distanceFromMainSequence: number
  types: number
}

export interface MetricsDocument {
  projects: ComponentMetrics[]
  namespaces: ComponentMetrics[]
  types: { id: string; name: string; fanIn: number; fanOut: number }[]
}

export interface BoundaryCall {
  caller: string
  callee: string
  sites: number
  inLoop: boolean
  inTransaction: boolean
}

export interface TableUsage {
  table: string
  moduleReaders: string[]
  moduleWriters: string[]
  outsideReaders: string[]
  outsideWriters: string[]
  ownership: 'shared' | 'moves_with_module' | 'stays'
}

export interface ReadinessFactor {
  key: string
  name: string
  score?: number
  weight: number
  detail: string
  findings: string[]
}

export interface PlanStep {
  order: number
  phase: string
  title: string
  pattern: string
  why: string
  tasks: string[]
  effort: 'S' | 'M' | 'L'
  rollback: string
  observability: string
  findings: string[]
}

export interface MigrationPlan {
  module: string
  readiness: {
    score: number
    band: 'ready' | 'needs_preparation' | 'not_ready'
    factors: ReadinessFactor[]
    blockers: string[]
    weights: Record<string, number>
    assumptions: string[]
  }
  steps: PlanStep[]
  testing: string[]
  risks: string[]
  caveat: string
}

export interface ExtractionReport {
  module: string
  matchedBy: 'project' | 'namespace'
  summary: {
    moduleTypes: number
    moduleMethods: number
    inboundCallEdges: number
    outboundCallEdges: number
    callsInLoops: number
    splitTransactions: number
    sharedTables: number
    contractTypes: number
    affectedEntryPoints?: number
    blastRadius?: number
    worstAddedLatencyMs?: number
    worstAvailability?: number
  }
  inbound: BoundaryCall[]
  outbound: BoundaryCall[]
  tables: TableUsage[]
  contractTypes: string[]
  findings: Finding[]
  distributed?: DistributedImpact
  plan?: MigrationPlan
}

export interface NetworkAssumptions {
  roundTripMs: number
  roundTripP99Ms: number
  loopIterations: number
  serviceAvailability: number
  callFailureRate: number
  latencyBudgetMs: number
  availabilityTarget: number
}

export interface RemoteCall {
  caller: string
  callee: string
  location?: string
  callsPerRequest: number
  loopDepth: number
}

export interface EntryImpact {
  id: string
  entry: string
  component: string
  remoteCalls: number
  sequentialRoundTrips: number
  addedLatencyP50Ms: number
  addedLatencyP99Ms: number
  availability: number
  dependsOn: string[]
  topCalls: RemoteCall[]
}

export interface DistributedImpact {
  assumptions: NetworkAssumptions
  entryPoints: number
  affectedEntryPoints: number
  blastRadius: {
    service: string
    failingEntryPoints: number
    entryPoints: number
    share: number
    byComponent: Record<string, number>
    examples: string[]
  }
  entries: EntryImpact[]
  limitations: string[]
}

export interface BoundaryMember {
  id: string
  name: string
  kind: NodeKind
  namespace?: string
  project?: string
}

export interface LinkWeights {
  code: number
  data: number
  history: number
  total: number
}

export interface CandidateBoundary {
  id: string
  name: string
  confidence: string
  cohesion: number
  types: number
  core: string[]
  projects: string[]
  namespaces: { namespace: string; types: number }[]
  tables: string[]
  sharedTables: string[]
  dependsOn: { candidate: string; weight: number }[]
  usedBy: { candidate: string; weight: number }[]
  internal: LinkWeights
  external: LinkWeights
  members: BoundaryMember[]
}

export interface BoundaryReport {
  snapshotId: string
  resolution: number
  modularity: number
  inputs: {
    types: number
    tables: number
    codeLinks: number
    dataLinks: number
    historyUsed: boolean
    historyCommits: number
    historyLinks: number
  }
  candidates: CandidateBoundary[]
  unclustered: BoundaryMember[]
  namespaceSplits: { namespace: string; types: number; candidates: { candidate: string; types: number }[] }[]
  sharedTables: { table: string; owner?: string; candidates: string[] }[]
  alternatives: { label: string; resolution: number; modularity: number; candidates: { name: string; types: number }[] }[]
  caveat: string
}

export interface Snapshot {
  graph: GraphDocument
  findings: FindingsDocument
  coverage: Coverage
  metrics?: MetricsDocument
  extractions: ExtractionReport[]
  boundaries?: BoundaryReport
  manifest?: SnapshotManifest
}

export interface SnapshotManifest {
  snapshotId: string
  input: string
  mode: string
  createdAt: string
  status: string
  files: string[]
}
