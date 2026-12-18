<script setup lang="ts">
import { computed, onMounted, ref, shallowRef } from 'vue'
import BoundariesView from './components/BoundariesView.vue'
import CoverageSummary from './components/CoverageSummary.vue'
import ExtractionView from './components/ExtractionView.vue'
import FindingDetail from './components/FindingDetail.vue'
import FindingsList from './components/FindingsList.vue'
import GraphView from './components/GraphView.vue'
import MetricsView from './components/MetricsView.vue'
import { candidateOf, candidateOrder } from './model/boundaries'
import { GraphIndex, levelFor, type Level } from './model/graph'
import { loadFromFiles, loadFromUrl, picked, servedSnapshot } from './model/snapshot'
import type { Evidence, Finding, Snapshot } from './model/types'

const snapshot = shallowRef<Snapshot | null>(null)
const index = computed(() => (snapshot.value ? new GraphIndex(snapshot.value.graph) : null))
const evidence = computed(() => new Map<string, Evidence>(snapshot.value?.graph.evidence.map((e) => [e.id, e]) ?? []))
const error = ref<string | null>(null)
const level = ref<Level>('namespace')
const tab = ref<'findings' | 'metrics' | 'extraction' | 'boundaries'>('findings')
const selectedFinding = ref<string | null>(null)
const selectedModule = ref<string | null>(null)
const selectedNode = ref<string | null>(null)
const selectedCandidate = ref<string | null>(null)
const showBoundaries = computed(() => tab.value === 'boundaries' && !!snapshot.value?.boundaries)
const groups = computed(() => (showBoundaries.value ? candidateOf(snapshot.value!.boundaries!) : null))
const groupOrder = computed(() => (showBoundaries.value ? candidateOrder(snapshot.value!.boundaries!) : null))

const allFindings = computed<Finding[]>(() => [
  ...(snapshot.value?.findings.findings ?? []),
  ...(snapshot.value?.extractions.flatMap((e) => e.findings) ?? []),
])
const finding = computed(() => allFindings.value.find((f) => f.id === selectedFinding.value) ?? null)
const extraction = computed(() => snapshot.value?.extractions.find((e) => e.module === selectedModule.value) ?? null)

const highlight = computed(() => {
  const nodes = new Set<string>()
  const pairs = new Set<string>()
  const idx = index.value
  if (!idx) return { nodes, pairs }
  if (finding.value) {
    for (const id of finding.value.subjects.nodes) {
      const mapped = idx.at(id, level.value)
      if (mapped) nodes.add(mapped)
    }
    for (const id of finding.value.subjects.edges) {
      const edge = idx.edges.get(id)
      if (!edge) continue
      const source = idx.at(edge.source, level.value)
      const target = idx.at(edge.target, level.value)
      if (source && target && source !== target) {
        pairs.add(`${source}>${target}`)
        nodes.add(source)
        nodes.add(target)
      }
    }
  } else if (showBoundaries.value && selectedCandidate.value) {
    const members = snapshot.value!.boundaries!.candidates.find((c) => c.name === selectedCandidate.value)?.members ?? []
    for (const m of members) nodes.add(m.id)
    for (const edge of idx.derive(level.value)) {
      if (nodes.has(edge.source) && nodes.has(edge.target)) pairs.add(`${edge.source}>${edge.target}`)
    }
  } else if (selectedNode.value) {
    nodes.add(selectedNode.value)
    for (const edge of idx.derive(level.value)) {
      if (edge.source === selectedNode.value || edge.target === selectedNode.value) {
        pairs.add(`${edge.source}>${edge.target}`)
        nodes.add(edge.source)
        nodes.add(edge.target)
      }
    }
  }
  return { nodes, pairs }
})

const moduleNodes = computed(() => {
  const result = new Set<string>()
  const idx = index.value
  const report = extraction.value
  if (!idx || !report || tab.value !== 'extraction') return result
  for (const node of idx.visibleNodes(level.value)) {
    const chain = [node, ...idx.ancestors(node.id)]
    const inside = report.matchedBy === 'project'
      ? chain.some((n) => n.kind === 'project' && n.name === report.module)
      : chain.some((n) => n.kind === 'namespace' && (n.name === report.module || n.name.startsWith(`${report.module}.`)))
    if (inside) result.add(node.id)
  }
  return result
})

const selectedNodeInfo = computed(() => {
  const idx = index.value
  if (!idx || !selectedNode.value) return null
  const node = idx.nodes.get(selectedNode.value)
  if (!node) return null
  const derived = idx.derive(level.value)
  return {
    node,
    project: idx.project(node.id)?.name,
    outgoing: derived.filter((d) => d.source === node.id).map((d) => ({ name: idx.nodes.get(d.target)?.name, weight: d.weight })),
    incoming: derived.filter((d) => d.target === node.id).map((d) => ({ name: idx.nodes.get(d.source)?.name, weight: d.weight })),
  }
})

function selectFinding(id: string) {
  selectedFinding.value = selectedFinding.value === id ? null : id
  selectedNode.value = null
  const f = allFindings.value.find((x) => x.id === id)
  if (f && selectedFinding.value) level.value = levelFor(f.ruleId)
}

function selectCandidate(name: string) {
  selectedCandidate.value = selectedCandidate.value === name ? null : name
  selectedFinding.value = null
  selectedNode.value = null
}

function openBoundaries() {
  tab.value = 'boundaries'
  level.value = 'type'
}

function selectNode(id: string | null) {
  selectedNode.value = id
  selectedFinding.value = null
}

function show(loaded: Snapshot) {
  snapshot.value = loaded
  selectedFinding.value = null
  selectedNode.value = null
  selectedCandidate.value = null
  if (tab.value === 'boundaries' && !loaded.boundaries) tab.value = 'findings'
  selectedModule.value = loaded.extractions[0]?.module ?? null
  error.value = null
}

async function openFiles(event: Event) {
  const input = event.target as HTMLInputElement
  const files = input.files
  if (!files || files.length === 0) return
  try {
    show(await loadFromFiles(Array.from(files, picked)))
  } catch (e) {
    error.value = (e as Error).message
  } finally {
    input.value = ''
  }
}

async function load(base: string) {
  try {
    show(await loadFromUrl(base))
  } catch (e) {
    error.value = (e as Error).message
  }
}

const served = ref(false)

onMounted(async () => {
  served.value = await servedSnapshot('./snapshot')
  await load(served.value ? './snapshot' : './sample')
})
</script>

<template>
  <div class="app">
    <header class="top">
      <div class="brand">
        <strong>Seamline</strong>
        <span class="muted">evidence-backed architecture analysis</span>
      </div>
      <div v-if="snapshot" class="loaded muted">
        <template v-if="snapshot.manifest">{{ snapshot.manifest.input }} · {{ snapshot.manifest.snapshotId }} · {{ new Date(snapshot.manifest.createdAt).toLocaleString() }}</template>
        <template v-else>Sample snapshot</template>
      </div>
      <div class="actions">
        <label class="file">
          Open snapshot folder
          <input type="file" webkitdirectory multiple @change="openFiles" />
        </label>
        <button v-if="served" @click="load('./snapshot')">Latest snapshot</button>
        <button @click="load('./sample')">Sample</button>
      </div>
    </header>

    <p v-if="error" class="error panel">{{ error }}</p>

    <template v-if="snapshot && index">
      <CoverageSummary :snapshot="snapshot" class="panel pad" />

      <main class="main">
        <section class="panel graph-panel">
          <div class="toolbar">
            <span class="muted">Level</span>
            <button v-for="l in (['project', 'namespace', 'type'] as Level[])" :key="l" :aria-pressed="level === l" @click="level = l">{{ l }}</button>
            <span v-if="groups && level === 'type'" class="legend muted">Color is the candidate boundary. Diamonds are interfaces.</span>
            <span v-else class="legend muted">Color is the project. Diamonds are interfaces. Red dashed edges belong to the selected finding.</span>
          </div>
          <GraphView
            :index="index"
            :level="level"
            :highlight-nodes="highlight.nodes"
            :highlight-pairs="highlight.pairs"
            :module-nodes="moduleNodes"
            :groups="groups"
            :group-order="groupOrder"
            @select="selectNode"
          />
        </section>

        <aside class="panel pad side">
          <FindingDetail v-if="finding" :finding="finding" :evidence="evidence" />
          <div v-else-if="selectedNodeInfo">
            <h3>{{ selectedNodeInfo.node.name }}</h3>
            <p class="muted">{{ selectedNodeInfo.node.kind }} in {{ selectedNodeInfo.project }}</p>
            <p v-if="selectedNodeInfo.node.locations[0]"><code>{{ selectedNodeInfo.node.locations[0].file }}:{{ selectedNodeInfo.node.locations[0].startLine }}</code></p>
            <h4>Depends on</h4>
            <ul><li v-for="d in selectedNodeInfo.outgoing" :key="d.name">{{ d.name }} <span class="muted">({{ d.weight }})</span></li></ul>
            <h4>Used by</h4>
            <ul><li v-for="d in selectedNodeInfo.incoming" :key="d.name">{{ d.name }} <span class="muted">({{ d.weight }})</span></li></ul>
          </div>
          <p v-else class="muted">Select a finding to see its evidence, or click a node to see its dependencies.</p>
        </aside>
      </main>

      <section class="panel pad">
        <nav class="tabs">
          <button :aria-pressed="tab === 'findings'" @click="tab = 'findings'">Findings ({{ snapshot.findings.findings.length }})</button>
          <button v-if="snapshot.metrics" :aria-pressed="tab === 'metrics'" @click="tab = 'metrics'">Coupling metrics</button>
          <button v-if="snapshot.boundaries" :aria-pressed="tab === 'boundaries'" @click="openBoundaries">Candidate boundaries ({{ snapshot.boundaries.candidates.length }})</button>
          <button
            v-for="e in snapshot.extractions"
            :key="e.module"
            :aria-pressed="tab === 'extraction' && selectedModule === e.module"
            @click="tab = 'extraction'; selectedModule = e.module; level = 'type'"
          >
            Extract {{ e.module }}
          </button>
        </nav>
        <FindingsList v-if="tab === 'findings'" :findings="snapshot.findings.findings" :selected="selectedFinding" @select="selectFinding" />
        <MetricsView v-else-if="tab === 'metrics' && snapshot.metrics" :metrics="snapshot.metrics" />
        <BoundariesView v-else-if="tab === 'boundaries' && snapshot.boundaries" :report="snapshot.boundaries" :selected="selectedCandidate" @select="selectCandidate" />
        <ExtractionView v-else-if="tab === 'extraction' && extraction" :report="extraction" :selected="selectedFinding" @select="selectFinding" />
      </section>
    </template>
    <p v-else-if="!error" class="muted">Loading…</p>
  </div>
</template>

<style scoped>
.app {
  max-width: 1440px;
  margin: 0 auto;
  padding: 16px;
  display: flex;
  flex-direction: column;
  gap: 12px;
}

.top {
  display: flex;
  justify-content: space-between;
  align-items: center;
}

.brand {
  display: flex;
  gap: 10px;
  align-items: baseline;
}

.brand strong {
  font-size: 18px;
}

.actions {
  display: flex;
  gap: 8px;
}

.loaded {
  margin-left: auto;
  margin-right: 16px;
  font-size: 13px;
}

.file {
  border: 1px solid var(--border);
  border-radius: 6px;
  padding: 4px 10px;
  background: var(--surface-1);
  cursor: pointer;
}

.file input {
  display: none;
}

.pad {
  padding: 14px 16px;
}

.main {
  display: grid;
  grid-template-columns: 1fr 360px;
  gap: 12px;
  height: 560px;
}

.graph-panel {
  display: flex;
  flex-direction: column;
  overflow: hidden;
}

.graph-panel > :last-child {
  flex: 1;
}

.toolbar {
  display: flex;
  gap: 6px;
  align-items: center;
  padding: 8px 10px;
  border-bottom: 1px solid var(--border);
}

.legend {
  margin-left: auto;
  font-size: 12px;
}

.side {
  overflow: auto;
}

.side h3 {
  margin: 0 0 4px;
}

.side h4 {
  margin: 14px 0 4px;
  font-size: 13px;
}

.side ul {
  padding-left: 18px;
  margin: 0;
}

.tabs {
  display: flex;
  gap: 6px;
  margin-bottom: 12px;
  flex-wrap: wrap;
}

.error {
  padding: 10px 14px;
  border-color: var(--highlight);
}
</style>
