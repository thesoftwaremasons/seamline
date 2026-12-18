<script setup lang="ts">
import { computed } from 'vue'
import type { MigrationPlan } from '../model/types'

const props = defineProps<{ plan: MigrationPlan; selected: string | null }>()
const emit = defineEmits<{ select: [id: string] }>()

const bands = { ready: 'Ready', needs_preparation: 'Needs preparation', not_ready: 'Not ready' } as const
const phases = computed(() => {
  const result = new Map<string, MigrationPlan['steps']>()
  for (const step of props.plan.steps) result.set(step.phase, [...(result.get(step.phase) ?? []), step])
  return [...result]
})
</script>

<template>
  <div class="plan">
    <div class="head">
      <div class="score" :class="plan.readiness.band">
        <strong>{{ plan.readiness.score }}</strong><span>/100</span>
      </div>
      <div>
        <h4>Readiness: {{ bands[plan.readiness.band] }}</h4>
        <p v-if="plan.readiness.blockers.length" class="blockers">Blocked by: {{ plan.readiness.blockers.join('; ') }}</p>
        <p class="muted">{{ plan.readiness.assumptions.join(' ') }}</p>
      </div>
    </div>
    <table>
      <thead><tr><th>Factor</th><th class="num">Score</th><th class="num">Weight</th><th>Evidence</th></tr></thead>
      <tbody>
        <tr v-for="f in plan.readiness.factors" :key="f.key">
          <td>{{ f.name }}</td>
          <td class="num" :class="{ weak: f.score !== undefined && f.score < 0.5 }">{{ f.score === undefined ? '—' : `${Math.round(f.score * 100)}%` }}</td>
          <td class="num">{{ f.weight }}</td>
          <td>{{ f.detail }}</td>
        </tr>
      </tbody>
    </table>

    <div v-for="[phase, steps] in phases" :key="phase" class="phase">
      <h4>{{ phase }}</h4>
      <ol>
        <li v-for="step in steps" :key="step.order" :value="step.order">
          <strong>{{ step.title }}</strong> <span class="muted">{{ step.pattern }} · effort {{ step.effort }}</span>
          <p>{{ step.why }}</p>
          <ul>
            <li v-for="task in step.tasks" :key="task">{{ task }}</li>
          </ul>
          <p class="muted">Rollback: {{ step.rollback }} Observability: {{ step.observability }}</p>
          <p v-if="step.findings.length" class="links">
            Evidence:
            <button v-for="id in step.findings" :key="id" :aria-pressed="selected === id" @click="emit('select', id)">{{ id }}</button>
          </p>
        </li>
      </ol>
    </div>

    <template v-if="plan.testing.length">
      <h4>Testing</h4>
      <ul>
        <li v-for="t in plan.testing" :key="t">{{ t }}</li>
      </ul>
    </template>
    <p class="muted">{{ plan.caveat }}</p>
  </div>
</template>

<style scoped>
.head {
  display: flex;
  gap: 16px;
  align-items: center;
}

.score {
  border: 2px solid var(--border);
  border-radius: 8px;
  padding: 6px 12px;
  font-variant-numeric: tabular-nums;
}

.score strong {
  font-size: 26px;
}

.score.ready {
  border-color: #00b894;
}

.score.needs_preparation {
  border-color: #f2a600;
}

.score.not_ready {
  border-color: var(--highlight);
}

.blockers,
.weak {
  color: var(--highlight);
}

h4 {
  margin: 14px 0 6px;
  font-size: 13px;
}

.phase h4 {
  text-transform: capitalize;
}

ol {
  padding-left: 20px;
  margin: 0;
  display: flex;
  flex-direction: column;
  gap: 10px;
}

ol p {
  margin: 4px 0;
}

ul {
  margin: 4px 0;
  padding-left: 18px;
}

.links button {
  font-size: 11px;
  padding: 1px 6px;
  margin-left: 4px;
}
</style>
