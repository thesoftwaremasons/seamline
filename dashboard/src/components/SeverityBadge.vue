<script setup lang="ts">
import { status } from '../model/palette'
import type { Severity } from '../model/types'

defineProps<{ severity: Severity }>()

const icons: Record<Severity, string> = { info: 'i', minor: '!', major: '!!', critical: '✕' }
</script>

<template>
  <span class="badge" :style="{ '--tone': status[severity] }">
    <span class="icon" aria-hidden="true">{{ icons[severity] }}</span>{{ severity }}
  </span>
</template>

<style scoped>
.badge {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  font-size: 12px;
  font-weight: 600;
  text-transform: uppercase;
  letter-spacing: 0.02em;
}

.icon {
  display: inline-grid;
  place-items: center;
  min-width: 16px;
  height: 16px;
  padding: 0 3px;
  border-radius: 8px;
  background: var(--tone);
  color: #191919;
  font-size: 10px;
}
</style>
