<script setup lang="ts">
import { computed } from 'vue'
import type { Evidence, Finding } from '../model/types'
import SeverityBadge from './SeverityBadge.vue'

const props = defineProps<{ finding: Finding; evidence: Map<string, Evidence> }>()

const sites = computed(() =>
  props.finding.evidence
    .map((id) => props.evidence.get(id))
    .filter((e): e is Evidence => e !== undefined)
    .slice(0, 25),
)
</script>

<template>
  <article class="detail">
    <header>
      <SeverityBadge :severity="finding.severity" />
      <code>{{ finding.ruleId }}</code>
      <span class="muted">confidence {{ finding.confidence }}</span>
    </header>
    <h3>{{ finding.title }}</h3>
    <p>{{ finding.message }}</p>
    <p class="muted">{{ finding.explanation }}</p>
    <p v-if="finding.remediation" class="remediation"><strong>Suggested fix.</strong> {{ finding.remediation }}</p>
    <dl v-if="Object.keys(finding.metrics).length">
      <template v-for="(value, key) in finding.metrics" :key="key">
        <dt class="muted">{{ key }}</dt>
        <dd>{{ value }}</dd>
      </template>
    </dl>
    <h4>Evidence</h4>
    <ul class="evidence">
      <li v-for="e in sites" :key="e.id">
        <code>{{ e.location ? `${e.location.file}:${e.location.startLine}` : e.subject }}</code>
        <span class="muted">{{ e.method }}</span>
      </li>
    </ul>
    <p v-if="finding.evidence.length > sites.length" class="muted">and {{ finding.evidence.length - sites.length }} more</p>
    <template v-if="finding.assumptions.length">
      <h4>Assumes</h4>
      <ul><li v-for="a in finding.assumptions" :key="a">{{ a }}</li></ul>
    </template>
    <template v-if="finding.limitations.length">
      <h4>Limitations</h4>
      <ul><li v-for="l in finding.limitations" :key="l" class="muted">{{ l }}</li></ul>
    </template>
  </article>
</template>

<style scoped>
header {
  display: flex;
  gap: 8px;
  align-items: center;
}

article p {
  overflow-wrap: anywhere;
}

h3 {
  margin: 8px 0 4px;
  font-size: 16px;
}

h4 {
  margin: 14px 0 6px;
  font-size: 13px;
}

.remediation {
  border-left: 3px solid var(--accent);
  padding-left: 8px;
}

dl {
  display: grid;
  grid-template-columns: max-content 1fr;
  gap: 2px 12px;
}

dd {
  margin: 0;
  font-variant-numeric: tabular-nums;
}

ul {
  padding-left: 18px;
  margin: 0;
}

.evidence {
  list-style: none;
  padding: 0;
  display: flex;
  flex-direction: column;
  gap: 4px;
}

.evidence li {
  display: flex;
  flex-direction: column;
}
</style>
