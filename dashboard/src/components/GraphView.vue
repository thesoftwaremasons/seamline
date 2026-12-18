<script setup lang="ts">
import cytoscape, { type Core, type ElementDefinition } from 'cytoscape'
import fcose from 'cytoscape-fcose'
import { onBeforeUnmount, onMounted, ref, watch } from 'vue'
import type { GraphIndex, Level } from '../model/graph'
import { seriesColor } from '../model/palette'

const props = defineProps<{
  index: GraphIndex
  level: Level
  highlightNodes: Set<string>
  highlightPairs: Set<string>
  moduleNodes: Set<string>
  groups?: Map<string, string> | null
  groupOrder?: Map<string, number> | null
}>()

const emit = defineEmits<{ select: [id: string | null] }>()

cytoscape.use(fcose)

const container = ref<HTMLDivElement>()
const tooltip = ref<{ x: number; y: number; text: string } | null>(null)
let cy: Core | undefined
const dark = window.matchMedia('(prefers-color-scheme: dark)')

function projectOrder(): Map<string, number> {
  const projects = props.index.document.nodes.filter((n) => n.kind === 'project').map((n) => n.name).sort()
  return new Map(projects.map((name, i) => [name, i]))
}

function elements(): ElementDefinition[] {
  const byCandidate = props.level === 'type' && props.groups && props.groupOrder
  const order = byCandidate ? props.groupOrder! : projectOrder()
  const nodes = props.index.visibleNodes(props.level)
  const visible = new Set(nodes.map((n) => n.id))
  const grouped = props.level !== 'project'
  const groupOf = (id: string) => (byCandidate ? props.groups!.get(id) ?? 'Not considered' : props.index.project(id)?.name ?? '')
  const result: ElementDefinition[] = []
  if (grouped) {
    const groups = new Set(nodes.map((n) => groupOf(n.id)))
    for (const group of [...groups].sort((a, b) => (order.get(a) ?? 99) - (order.get(b) ?? 99) || a.localeCompare(b))) {
      result.push({ data: { id: `group:${group}`, label: group, color: seriesColor(order.get(group) ?? 99, dark.matches) }, classes: 'group' })
    }
  }
  const perGroup = new Map<string, number>()
  for (const n of nodes) {
    const group = groupOf(n.id)
    const slot = order.get(group) ?? 0
    const i = perGroup.get(group) ?? 0
    perGroup.set(group, i + 1)
    result.push({
      data: {
        id: n.id,
        label: n.name,
        project: props.index.project(n.id)?.name ?? '',
        parent: grouped ? `group:${group}` : undefined,
        color: seriesColor(order.get(group) ?? 99, dark.matches),
        kind: n.kind,
      },
      position: { x: (slot % 4) * 420 + (i % 4) * 90, y: Math.floor(slot / 4) * 420 + Math.floor(i / 4) * 70 },
    })
  }
  for (const edge of props.index.derive(props.level)) {
    if (!visible.has(edge.source) || !visible.has(edge.target)) continue
    result.push({
      data: {
        id: `${edge.source}>${edge.target}`,
        source: edge.source,
        target: edge.target,
        weight: edge.weight,
        width: Math.min(1 + Math.log2(edge.weight + 1), 6),
        kinds: edge.kinds.join(', '),
      },
    })
  }
  return result
}

function applyHighlight() {
  if (!cy) return
  const anyHighlight = props.highlightNodes.size > 0
  cy.batch(() => {
    cy!.elements().removeClass('hl faded module')
    cy!.nodes(':not(.group)').forEach((n) => {
      if (props.moduleNodes.has(n.id())) n.addClass('module')
      if (anyHighlight) n.addClass(props.highlightNodes.has(n.id()) ? 'hl' : 'faded')
    })
    cy!.edges().forEach((e) => {
      if (anyHighlight) e.addClass(props.highlightPairs.has(e.id()) ? 'hl' : 'faded')
    })
  })
}

function render() {
  if (!container.value) return
  cy?.destroy()
  const css = getComputedStyle(document.documentElement)
  const text = css.getPropertyValue('--text-primary').trim()
  const muted = css.getPropertyValue('--text-secondary').trim()
  const surface = css.getPropertyValue('--surface-1').trim()
  const highlight = css.getPropertyValue('--highlight').trim()
  const module = css.getPropertyValue('--module').trim()
  cy = cytoscape({
    container: container.value,
    elements: elements(),
    wheelSensitivity: 0.3,
    style: [
      {
        selector: 'node',
        style: {
          'background-color': 'data(color)',
          label: 'data(label)',
          color: text,
          'font-size': 11,
          'text-valign': 'bottom',
          'text-margin-y': 4,
          'text-background-color': surface,
          'text-background-opacity': 0.8,
          'text-background-padding': '2px',
          width: 16,
          height: 16,
          'border-width': 2,
          'border-color': surface,
        },
      },
      { selector: 'node[kind = "interface"]', style: { shape: 'diamond' } },
      {
        selector: 'node.group',
        style: {
          'background-color': 'data(color)',
          'background-opacity': 0.08,
          'border-color': 'data(color)',
          'border-width': 1,
          shape: 'round-rectangle',
          label: 'data(label)',
          'text-valign': 'top',
          'text-halign': 'center',
          'text-margin-y': -4,
          'font-size': 12,
          'font-weight': 'bold',
          padding: '18px',
        },
      },
      {
        selector: 'edge',
        style: {
          width: 'data(width)',
          'line-color': muted,
          'target-arrow-color': muted,
          'target-arrow-shape': 'triangle',
          'arrow-scale': 0.8,
          'curve-style': 'bezier',
          opacity: 0.55,
        },
      },
      { selector: 'node.module', style: { 'border-color': module, 'border-width': 4, shape: 'round-rectangle' } },
      { selector: 'node.hl', style: { 'border-color': highlight, 'border-width': 4, 'font-weight': 'bold', 'font-size': 14 } },
      { selector: 'edge.hl', style: { 'line-color': highlight, 'target-arrow-color': highlight, opacity: 1, 'line-style': 'dashed' } },
      { selector: '.faded', style: { opacity: 0.25 } },
    ],
    layout:
      props.level === 'project'
        ? { name: 'breadthfirst', directed: true, spacingFactor: 1.4, padding: 30 }
        : ({ name: 'fcose', animate: false, randomize: false, quality: 'proof', nodeRepulsion: 9000, idealEdgeLength: 90, nestingFactor: 0.4, gravity: 0.2, packComponents: true, padding: 30 } as cytoscape.LayoutOptions),
  })
  cy.on('tap', 'node', (event) => {
    if (!event.target.hasClass('group')) emit('select', event.target.id())
  })
  cy.on('tap', (event) => {
    if (event.target === cy) emit('select', null)
  })
  cy.on('mouseover', 'node:childless, edge', (event) => {
    const el = event.target
    const p = event.renderedPosition
    tooltip.value = el.isNode()
      ? { x: p.x, y: p.y, text: `${el.data('label')}\n${el.data('project')}` }
      : { x: p.x, y: p.y, text: `${cy!.getElementById(el.data('source')).data('label')} → ${cy!.getElementById(el.data('target')).data('label')}\n${el.data('weight')} dependencies (${el.data('kinds')})` }
  })
  cy.on('mouseout', 'node, edge', () => (tooltip.value = null))
  applyHighlight()
}

onMounted(() => {
  render()
  dark.addEventListener('change', render)
})
onBeforeUnmount(() => {
  dark.removeEventListener('change', render)
  cy?.destroy()
})
watch(() => [props.index, props.level, props.groups], render)
watch(() => [props.highlightNodes, props.highlightPairs, props.moduleNodes], applyHighlight)

defineExpose({ fit: () => cy?.fit(undefined, 30) })
</script>

<template>
  <div class="graph">
    <div ref="container" class="canvas" role="img" :aria-label="`Dependency graph at ${level} level`"></div>
    <div v-if="tooltip" class="tooltip" :style="{ left: `${tooltip.x + 12}px`, top: `${tooltip.y + 12}px` }">{{ tooltip.text }}</div>
  </div>
</template>

<style scoped>
.graph {
  position: relative;
  height: 100%;
  min-height: 420px;
}

.canvas {
  position: absolute;
  inset: 0;
}

.tooltip {
  position: absolute;
  pointer-events: none;
  white-space: pre;
  background: var(--surface-1);
  border: 1px solid var(--border);
  border-radius: 6px;
  padding: 6px 8px;
  font-size: 12px;
  box-shadow: 0 2px 8px rgb(0 0 0 / 0.12);
}
</style>
