<script setup lang="ts">
import { computed, ref } from 'vue'
import type { Finding, Severity } from '../model/types'
import SeverityBadge from './SeverityBadge.vue'

const props = defineProps<{ findings: Finding[]; selected: string | null }>()
const emit = defineEmits<{ select: [id: string] }>()

const order: Severity[] = ['critical', 'major', 'minor', 'info']
const rule = ref<string | null>(null)
const rules = computed(() => [...new Set(props.findings.map((f) => f.ruleId))].sort())
const visible = computed(() =>
  props.findings
    .filter((f) => !rule.value || f.ruleId === rule.value)
    .sort((a, b) => order.indexOf(a.severity) - order.indexOf(b.severity) || a.ruleId.localeCompare(b.ruleId)),
)
</script>

<template>
  <div class="findings">
    <div class="filters">
      <button :aria-pressed="rule === null" @click="rule = null">All</button>
      <button v-for="r in rules" :key="r" :aria-pressed="rule === r" @click="rule = r">{{ r }}</button>
    </div>
    <p v-if="visible.length === 0" class="muted">No findings.</p>
    <ul>
      <li v-for="f in visible" :key="f.id">
        <button class="item" :aria-pressed="selected === f.id" @click="emit('select', f.id)">
          <span class="head"><SeverityBadge :severity="f.severity" /><code>{{ f.ruleId }}</code><span class="muted">{{ f.confidence }}</span></span>
          <span class="title">{{ f.title }}</span>
          <span class="message muted">{{ f.message }}</span>
        </button>
      </li>
    </ul>
  </div>
</template>

<style scoped>
.filters {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
  margin-bottom: 10px;
}

.filters button {
  font-size: 12px;
}

ul {
  list-style: none;
  margin: 0;
  padding: 0;
  display: flex;
  flex-direction: column;
  gap: 6px;
}

.item {
  width: 100%;
  text-align: left;
  display: flex;
  flex-direction: column;
  gap: 3px;
  padding: 8px 10px;
}

.head {
  display: flex;
  gap: 8px;
  align-items: center;
}

.title {
  font-weight: 600;
}

.message {
  font-size: 12px;
  overflow-wrap: anywhere;
}
</style>
