<script setup lang="ts">
import type { ExtractionReport } from '../model/types'
import SeverityBadge from './SeverityBadge.vue'
import DistributedImpactView from './DistributedImpactView.vue'
import MigrationPlanView from './MigrationPlanView.vue'

defineProps<{ report: ExtractionReport; selected: string | null }>()
const emit = defineEmits<{ select: [id: string] }>()

const ownership = { shared: 'Shared', moves_with_module: 'Moves with module', stays: 'Stays' } as const
</script>

<template>
  <div class="extraction">
    <div class="tiles">
      <div><span class="muted">Network N+1 risks</span><strong>{{ report.summary.callsInLoops }}</strong></div>
      <div><span class="muted">Split transactions</span><strong>{{ report.summary.splitTransactions }}</strong></div>
      <div><span class="muted">Shared tables</span><strong>{{ report.summary.sharedTables }}</strong></div>
      <div><span class="muted">Calls in / out</span><strong>{{ report.summary.inboundCallEdges }} / {{ report.summary.outboundCallEdges }}</strong></div>
      <div><span class="muted">Contract types</span><strong>{{ report.summary.contractTypes }}</strong></div>
    </div>

    <h4>Findings</h4>
    <p v-if="report.findings.length === 0" class="muted">Nothing blocks extracting this module.</p>
    <ul class="findings">
      <li v-for="f in report.findings" :key="f.id">
        <button :aria-pressed="selected === f.id" @click="emit('select', f.id)">
          <SeverityBadge :severity="f.severity" /> <code>{{ f.ruleId }}</code> {{ f.message }}
        </button>
      </li>
    </ul>

    <details v-if="report.plan" class="plan" open>
      <summary><strong>Migration plan</strong> <span class="muted">readiness {{ report.plan.readiness.score }}/100, {{ report.plan.steps.length }} steps</span></summary>
      <MigrationPlanView :plan="report.plan" :selected="selected" @select="(id) => emit('select', id)" />
    </details>

    <DistributedImpactView v-if="report.distributed" :impact="report.distributed" :service="report.module" />

    <div class="grid">
      <section>
        <h4>Calls into {{ report.module }}</h4>
        <table>
          <thead><tr><th>Caller</th><th>Callee</th><th class="num">Sites</th><th>Risk</th></tr></thead>
          <tbody>
            <tr v-for="c in report.inbound" :key="c.caller + c.callee">
              <td>{{ c.caller }}</td><td>{{ c.callee }}</td><td class="num">{{ c.sites }}</td>
              <td>{{ [c.inLoop ? 'in loop' : '', c.inTransaction ? 'in transaction' : ''].filter(Boolean).join(', ') }}</td>
            </tr>
          </tbody>
        </table>
        <p v-if="report.outbound.length" class="muted">{{ report.outbound.length }} calls go the other way.</p>
      </section>
      <section>
        <h4>Tables</h4>
        <table>
          <thead><tr><th>Table</th><th>Ownership</th><th>Writers</th></tr></thead>
          <tbody>
            <tr v-for="t in report.tables" :key="t.table">
              <td><code>{{ t.table }}</code></td>
              <td>{{ ownership[t.ownership] }}</td>
              <td>{{ [...t.moduleWriters, ...t.outsideWriters].join(', ') || 'none seen' }}</td>
            </tr>
          </tbody>
        </table>
        <h4>Becomes an API contract</h4>
        <p>{{ report.contractTypes.join(', ') || 'Nothing' }}</p>
      </section>
    </div>
  </div>
</template>

<style scoped>
.tiles {
  display: flex;
  gap: 24px;
  flex-wrap: wrap;
}

.tiles div {
  display: flex;
  flex-direction: column;
}

.tiles strong {
  font-size: 22px;
  font-variant-numeric: tabular-nums;
}

h4 {
  margin: 16px 0 6px;
  font-size: 13px;
}

.findings {
  list-style: none;
  padding: 0;
  margin: 0;
  display: flex;
  flex-direction: column;
  gap: 6px;
}

.findings button {
  width: 100%;
  text-align: left;
}

.plan {
  margin-top: 16px;
  border: 1px solid var(--border);
  border-radius: 8px;
  padding: 10px 14px;
}

.plan summary {
  cursor: pointer;
}

.grid {
  display: grid;
  grid-template-columns: 1fr 1fr;
  gap: 24px;
}
</style>
