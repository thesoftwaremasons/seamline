<script setup lang="ts">
import { computed } from 'vue'
import { seriesColor } from '../model/palette'
import type { BoundaryReport } from '../model/types'

const props = defineProps<{ report: BoundaryReport; selected: string | null }>()
const emit = defineEmits<{ select: [name: string] }>()

const dark = window.matchMedia('(prefers-color-scheme: dark)').matches
const percent = (value: number) => `${Math.round(value * 100)}%`
const history = computed(() =>
  props.report.inputs.historyUsed
    ? `${props.report.inputs.historyCommits} commits of git history`
    : 'no git history (analyze with --history to add it)',
)
const candidate = computed(() => props.report.candidates.find((c) => c.name === props.selected) ?? null)
</script>

<template>
  <div class="boundaries">
    <p class="muted">
      {{ report.candidates.length }} candidates from {{ report.inputs.types }} types, clustered on code dependencies, shared tables and {{ history }}.
      Modularity {{ report.modularity.toFixed(2) }}. {{ report.caveat }}
    </p>
    <div class="layout">
      <table>
        <thead>
          <tr><th>Candidate</th><th class="num">Types</th><th class="num">Cohesion</th><th>Core types</th><th>Shared tables</th><th>Confidence</th></tr>
        </thead>
        <tbody>
          <tr v-for="(c, i) in report.candidates" :key="c.id" :class="{ active: c.name === selected }" @click="emit('select', c.name)">
            <td class="name"><span class="swatch" :style="{ background: seriesColor(i, dark) }"></span>{{ c.name }}</td>
            <td class="num">{{ c.types }}</td>
            <td class="num" :class="{ weak: c.cohesion < 0.5 }">{{ percent(c.cohesion) }}</td>
            <td>{{ c.core.join(', ') }}</td>
            <td :class="{ weak: c.sharedTables.length > 0 }">{{ c.sharedTables.join(', ') || '—' }}</td>
            <td>{{ c.confidence }}</td>
          </tr>
        </tbody>
      </table>
      <section v-if="candidate" class="detail">
        <h4>{{ candidate.name }}</h4>
        <p class="muted">
          Inside: code {{ candidate.internal.code }}, data {{ candidate.internal.data }}, history {{ candidate.internal.history }}.
          Across the boundary: code {{ candidate.external.code }}, data {{ candidate.external.data }}, history {{ candidate.external.history }}.
        </p>
        <h4>Namespaces</h4>
        <p>{{ candidate.namespaces.map((n) => `${n.namespace} (${n.types})`).join(', ') }}</p>
        <h4>Owns tables</h4>
        <p>{{ candidate.tables.join(', ') || 'None' }}</p>
        <h4>Depends on</h4>
        <p>{{ candidate.dependsOn.map((d) => `${d.candidate} (${d.weight})`).join(', ') || 'Nothing' }}</p>
        <h4>Used by</h4>
        <p>{{ candidate.usedBy.map((d) => `${d.candidate} (${d.weight})`).join(', ') || 'Nothing' }}</p>
      </section>
      <section v-else class="detail">
        <template v-if="report.namespaceSplits.length">
          <h4>Namespaces split across candidates</h4>
          <ul>
            <li v-for="s in report.namespaceSplits" :key="s.namespace">
              {{ s.namespace }}: {{ s.candidates.map((c) => `${c.candidate} (${c.types})`).join(', ') }}
            </li>
          </ul>
        </template>
        <template v-if="report.sharedTables.length">
          <h4>Tables used by more than one candidate</h4>
          <ul>
            <li v-for="t in report.sharedTables" :key="t.table">{{ t.table }}: {{ t.candidates.join(', ') }}</li>
          </ul>
        </template>
        <h4>Alternatives</h4>
        <ul>
          <li v-for="a in report.alternatives" :key="a.label">
            {{ a.label }} (resolution {{ a.resolution }}): {{ a.candidates.length }} candidates, modularity {{ a.modularity.toFixed(2) }}
          </li>
        </ul>
        <p class="muted">Select a candidate to see its namespaces, tables and dependencies.</p>
      </section>
    </div>
  </div>
</template>

<style scoped>
.layout {
  display: grid;
  grid-template-columns: 3fr 2fr;
  gap: 16px;
  align-items: start;
}

tbody tr {
  cursor: pointer;
}

tr.active td {
  background: color-mix(in srgb, var(--accent) 12%, transparent);
}

.name {
  white-space: nowrap;
}

.swatch {
  display: inline-block;
  width: 10px;
  height: 10px;
  border-radius: 2px;
  margin-right: 6px;
}

.weak {
  color: var(--highlight);
}

h4 {
  margin: 12px 0 4px;
  font-size: 13px;
}

.detail h4:first-child {
  margin-top: 0;
}

.detail p,
.detail ul {
  margin: 0;
}

.detail ul {
  padding-left: 18px;
}
</style>
