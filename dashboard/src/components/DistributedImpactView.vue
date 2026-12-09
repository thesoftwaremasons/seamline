<script setup lang="ts">
import { computed } from 'vue'
import type { DistributedImpact } from '../model/types'
import { percent } from '../model/format'

const props = defineProps<{ impact: DistributedImpact; service: string }>()

const a = computed(() => props.impact.assumptions)
const worstLatency = computed(() => Math.max(0, ...props.impact.entries.map((e) => e.addedLatencyP50Ms)))
const worstAvailability = computed(() => Math.min(1, ...props.impact.entries.map((e) => e.availability)))
const scale = computed(() => Math.max(worstLatency.value, a.value.latencyBudgetMs) * 1.1)
const width = (ms: number) => `${(ms / scale.value) * 100}%`
</script>

<template>
  <section class="distributed">
    <h4>Distributed impact</h4>
    <p class="muted model">
      A model, not a measurement: {{ a.roundTripMs }} ms per round trip (p99 {{ a.roundTripP99Ms }} ms), loops run
      {{ a.loopIterations }} times, each service is up {{ percent(a.serviceAvailability) }}, each call fails
      {{ percent(a.callFailureRate) }} of the time. Change these with <code>--assume</code>.
    </p>

    <div class="tiles">
      <div>
        <span class="muted">If {{ service }} is down</span>
        <strong>{{ impact.blastRadius.failingEntryPoints }} of {{ impact.blastRadius.entryPoints }}</strong>
        <span class="muted">entry points fail ({{ percent(impact.blastRadius.share, 0) }})</span>
      </div>
      <div>
        <span class="muted">Worst added latency</span>
        <strong>{{ worstLatency }} ms</strong>
        <span class="muted">p50, budget {{ a.latencyBudgetMs }} ms</span>
      </div>
      <div>
        <span class="muted">Worst request path</span>
        <strong>{{ percent(worstAvailability) }}</strong>
        <span class="muted">available, target {{ percent(a.availabilityTarget) }}</span>
      </div>
    </div>

    <p v-if="impact.entries.length === 0" class="muted">No entry point would make a remote call.</p>
    <table v-else>
      <thead>
        <tr>
          <th>Entry point</th>
          <th class="num">Remote calls</th>
          <th class="num">Round trips</th>
          <th>Added latency (p50)</th>
          <th class="num">p99 bound</th>
          <th class="num">Availability</th>
        </tr>
      </thead>
      <tbody>
        <tr v-for="e in impact.entries" :key="e.id">
          <td>
            {{ e.entry }}
            <div v-if="e.topCalls.length" class="muted call">
              via {{ e.topCalls[0].caller }} → {{ e.topCalls[0].callee }}<template v-if="e.topCalls[0].location"> ({{ e.topCalls[0].location }})</template>
            </div>
          </td>
          <td class="num">{{ e.remoteCalls }}</td>
          <td class="num">{{ e.sequentialRoundTrips }}</td>
          <td class="nowrap">
            <div class="bar" :title="`${e.addedLatencyP50Ms} ms of ${a.latencyBudgetMs} ms budget`">
              <span class="fill" :style="{ width: width(e.addedLatencyP50Ms) }" />
              <span class="budget" :style="{ left: width(a.latencyBudgetMs) }" />
            </div>
            <span class="value">{{ e.addedLatencyP50Ms }} ms</span>
            <span v-if="e.addedLatencyP50Ms > a.latencyBudgetMs" class="over">▲ over budget</span>
          </td>
          <td class="num">{{ e.addedLatencyP99Ms }} ms</td>
          <td class="num nowrap">
            {{ percent(e.availability) }}
            <span v-if="e.availability < a.availabilityTarget" class="over">▼ below target</span>
          </td>
        </tr>
      </tbody>
    </table>
  </section>
</template>

<style scoped>
.model {
  margin: 0 0 10px;
}

.tiles {
  display: flex;
  gap: 32px;
  flex-wrap: wrap;
  margin-bottom: 12px;
}

.tiles div {
  display: flex;
  flex-direction: column;
}

.tiles strong {
  font-size: 22px;
  font-variant-numeric: tabular-nums;
}

.nowrap {
  white-space: nowrap;
}

.call {
  font-size: 12px;
}

.bar {
  position: relative;
  display: inline-block;
  width: 120px;
  height: 8px;
  vertical-align: middle;
  margin-right: 8px;
}

.fill {
  position: absolute;
  left: 0;
  top: 0;
  bottom: 0;
  border-radius: 0 4px 4px 0;
  background: var(--accent);
}

.budget {
  position: absolute;
  top: -3px;
  bottom: -3px;
  width: 2px;
  background: var(--text-secondary);
}

.value {
  font-variant-numeric: tabular-nums;
}

.over {
  margin-left: 6px;
  font-size: 12px;
  color: var(--text-secondary);
}
</style>
