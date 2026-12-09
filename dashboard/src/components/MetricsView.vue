<script setup lang="ts">
import { computed, ref } from 'vue'
import type { ComponentMetrics, MetricsDocument } from '../model/types'

const props = defineProps<{ metrics: MetricsDocument }>()

const scope = ref<'projects' | 'namespaces'>('projects')
const hovered = ref<ComponentMetrics | null>(null)
const rows = computed(() => [...props.metrics[scope.value]].sort((a, b) => b.distanceFromMainSequence - a.distanceFromMainSequence))

const size = 260
const pad = 32
const x = (instability: number) => pad + instability * (size - 2 * pad)
const y = (abstractness: number) => size - pad - abstractness * (size - 2 * pad)
const labelled = computed(() => {
  const placed: { x: number; y: number }[] = []
  const result = new Set<string>()
  for (const r of rows.value) {
    const point = { x: x(r.instability), y: y(r.abstractness) }
    if (result.size >= 6 || placed.some((p) => Math.abs(p.x - point.x) < 70 && Math.abs(p.y - point.y) < 14)) continue
    placed.push(point)
    result.add(r.id)
  }
  return result
})
</script>

<template>
  <div class="metrics">
    <div class="filters">
      <button :aria-pressed="scope === 'projects'" @click="scope = 'projects'">Projects</button>
      <button :aria-pressed="scope === 'namespaces'" @click="scope = 'namespaces'">Namespaces</button>
    </div>
    <div class="layout">
      <figure>
        <svg :viewBox="`0 0 ${size} ${size}`" role="img" aria-label="Abstractness against instability, with the main sequence">
          <line :x1="x(0)" :y1="y(1)" :x2="x(1)" :y2="y(0)" class="sequence" />
          <line :x1="x(0)" :y1="y(0)" :x2="x(1)" :y2="y(0)" class="axis" />
          <line :x1="x(0)" :y1="y(0)" :x2="x(0)" :y2="y(1)" class="axis" />
          <text :x="x(0.5)" :y="size - 6" class="axis-label" text-anchor="middle">Instability</text>
          <text :x="10" :y="y(0.5)" class="axis-label" text-anchor="middle" :transform="`rotate(-90 10 ${y(0.5)})`">Abstractness</text>
          <text :x="x(0)" :y="y(0) + 14" class="tick" text-anchor="middle">0</text>
          <text :x="x(1)" :y="y(0) + 14" class="tick" text-anchor="middle">1</text>
          <text :x="x(0) - 6" :y="y(1) + 4" class="tick" text-anchor="end">1</text>
          <g v-for="r in rows" :key="r.id" @mouseenter="hovered = r" @mouseleave="hovered = null">
            <circle :cx="x(r.instability)" :cy="y(r.abstractness)" r="12" class="hit" />
            <circle :cx="x(r.instability)" :cy="y(r.abstractness)" r="4.5" class="dot" />
            <text v-if="labelled.has(r.id)" :x="x(r.instability) + 7" :y="y(r.abstractness) - 6" class="point-label">{{ r.name }}</text>
          </g>
        </svg>
        <figcaption class="muted">
          <template v-if="hovered">{{ hovered.name }}: I {{ hovered.instability }}, A {{ hovered.abstractness }}, D {{ hovered.distanceFromMainSequence }}</template>
          <template v-else>Points far from the diagonal are either rigid and concrete (bottom left) or abstract and unused (top right).</template>
        </figcaption>
      </figure>
      <table>
        <thead>
          <tr><th>Name</th><th class="num">Ca</th><th class="num">Ce</th><th class="num">I</th><th class="num">A</th><th class="num">D</th><th class="num">Types</th></tr>
        </thead>
        <tbody>
          <tr v-for="r in rows" :key="r.id" :class="{ active: hovered?.id === r.id }">
            <td>{{ r.name }}</td>
            <td class="num">{{ r.afferentCoupling }}</td>
            <td class="num">{{ r.efferentCoupling }}</td>
            <td class="num">{{ r.instability.toFixed(2) }}</td>
            <td class="num">{{ r.abstractness.toFixed(2) }}</td>
            <td class="num">{{ r.distanceFromMainSequence.toFixed(2) }}</td>
            <td class="num">{{ r.types }}</td>
          </tr>
        </tbody>
      </table>
    </div>
  </div>
</template>

<style scoped>
.filters {
  display: flex;
  gap: 6px;
  margin-bottom: 10px;
}

.layout {
  display: grid;
  grid-template-columns: 280px 1fr;
  gap: 16px;
  align-items: start;
}

figure {
  margin: 0;
}

svg {
  width: 100%;
}

.sequence {
  stroke: var(--text-secondary);
  stroke-dasharray: 4 4;
  stroke-width: 1;
}

.axis {
  stroke: var(--border);
  stroke-width: 1;
}

.axis-label,
.tick {
  fill: var(--text-secondary);
  font-size: 10px;
}

.point-label {
  fill: var(--text-primary);
  font-size: 9px;
}

.dot {
  fill: var(--accent);
  stroke: var(--surface-1);
  stroke-width: 2;
}

.hit {
  fill: transparent;
}

tr.active td {
  background: color-mix(in srgb, var(--accent) 12%, transparent);
}
</style>
