<script setup lang="ts">
import { computed } from 'vue'
import type { Snapshot } from '../model/types'

const props = defineProps<{ snapshot: Snapshot }>()

const tiles = computed(() => {
  const c = props.snapshot.coverage
  return [
    { label: 'References resolved', value: `${(c.references.resolvedRatio * 100).toFixed(1)}%`, detail: `${c.references.resolved} of ${c.references.total}` },
    { label: 'Projects loaded', value: `${c.projects.loaded}/${c.projects.total}`, detail: c.projects.failed.length ? `${c.projects.failed.length} failed` : 'none failed' },
    { label: 'Nodes', value: props.snapshot.graph.nodes.length.toLocaleString(), detail: `${props.snapshot.graph.edges.length.toLocaleString()} edges` },
    { label: 'Findings', value: props.snapshot.findings.findings.length.toString(), detail: `${c.compilationErrors} compile errors` },
  ]
})
</script>

<template>
  <section class="summary">
    <div class="mode" :class="snapshot.coverage.mode">
      <strong>{{ snapshot.coverage.mode === 'safe' ? 'Safe mode' : 'Trusted mode' }}</strong>
      <span class="muted">{{ snapshot.graph.snapshot.id }}</span>
    </div>
    <div v-for="tile in tiles" :key="tile.label" class="tile">
      <span class="muted">{{ tile.label }}</span>
      <strong>{{ tile.value }}</strong>
      <span class="muted small">{{ tile.detail }}</span>
    </div>
  </section>
</template>

<style scoped>
.summary {
  display: flex;
  gap: 24px;
  align-items: center;
  flex-wrap: wrap;
}

.mode,
.tile {
  display: flex;
  flex-direction: column;
  gap: 2px;
}

.tile strong {
  font-size: 22px;
  font-weight: 600;
  font-variant-numeric: tabular-nums;
}

.small {
  font-size: 12px;
}

.mode.safe strong {
  color: #b07a00;
}
</style>
