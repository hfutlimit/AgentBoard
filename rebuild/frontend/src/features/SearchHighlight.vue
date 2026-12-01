<script setup lang="ts">
import { computed } from 'vue'
const props = defineProps<{ text: string; query: string }>()
const parts = computed(() => {
  const term = props.query.trim()
  if (!term) return [{ text: props.text, match: false }]
  const escaped = term.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')
  const fragments: { text: string; match: boolean }[] = []
  let start = 0
  for (const m of props.text.matchAll(new RegExp(escaped, 'igu'))) {
    const index = m.index ?? 0
    if (index > start) fragments.push({ text: props.text.slice(start, index), match: false })
    fragments.push({ text: m[0], match: true })
    start = index + m[0].length
  }
  if (start < props.text.length) fragments.push({ text: props.text.slice(start), match: false })
  return fragments
})
</script>
<template>
  <template v-for="(part, i) in parts" :key="i">
    <mark v-if="part.match">{{ part.text }}</mark>
    <template v-else>{{ part.text }}</template>
  </template>
</template>
<style scoped>
mark {
  color: inherit;
  background: color-mix(in srgb, #dfba5b 40%, transparent);
  border-radius: 2px;
}
</style>
