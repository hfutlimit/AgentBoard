<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { RouterLink } from 'vue-router'
import { History, Pin, PinOff, X } from 'lucide-vue-next'
import { profile } from '../api'
import { entityLink, names, type Kind, type WorkItem } from './board'
const props = defineProps<{ project: number; kind?: Kind; item?: WorkItem }>()
type Entry = { kind: Kind; id: number; title: string; pinned: boolean }
const rows = ref<Entry[]>([]),
  expanded = ref(false)
const key = computed(() => `ab:workspace-contexts:${profile.value?.id}:${props.project}`)
function read() {
  try {
    const saved = JSON.parse(localStorage.getItem(key.value) || '[]')
    rows.value = Array.isArray(saved)
      ? saved
          .filter(
            (r: Entry) =>
              r &&
              Object.hasOwn(names, r.kind) &&
              Number.isSafeInteger(r.id) &&
              typeof r.title === 'string'
          )
          .slice(0, 20)
      : []
  } catch {
    rows.value = []
  }
}
function store() {
  try {
    localStorage.setItem(key.value, JSON.stringify(rows.value))
  } catch {
    /* Private browsing may disable storage. */
  }
}
watch(
  () => [key.value, props.kind, props.item?.id, props.item?.title] as const,
  () => {
    read()
    if (!profile.value || !props.kind || !props.item) return
    const { id, title } = props.item,
      kind = props.kind,
      previous = rows.value.find((r) => r.id === id && r.kind === kind)
    const updated = [
      { kind, id, title, pinned: previous?.pinned || false },
      ...rows.value.filter((r) => r !== previous)
    ]
    rows.value = updated
      .filter((r) => r.pinned)
      .concat(updated.filter((r) => !r.pinned))
      .slice(0, 20)
    store()
  },
  { immediate: true }
)
function pinned(row: Entry) {
  row.pinned = !row.pinned
  rows.value.sort((a, b) => Number(b.pinned) - Number(a.pinned))
  store()
}
function remove(row: Entry) {
  rows.value = rows.value.filter((r) => r !== row)
  store()
}
</script>
<template>
  <div v-if="rows.length" class="contexts">
    <button class="context-toggle" :aria-expanded="expanded" @click="expanded = !expanded">
      <History :size="15" />
      最近查看
      <span>{{ rows.length }}</span>
    </button>
    <div v-if="expanded" class="context-menu">
      <div v-for="r in rows" :key="r.kind + r.id" class="context-line">
        <RouterLink :to="entityLink(project, r.kind, r.id)" @click="expanded = false">
          <small>{{ names[r.kind] }} #{{ r.id }}</small>
          <strong>{{ r.title }}</strong>
        </RouterLink>
        <button :aria-label="(r.pinned ? '取消固定' : '固定') + r.title" @click="pinned(r)">
          <component :is="r.pinned ? PinOff : Pin" :size="14" />
        </button>
        <button :aria-label="'移除记录 ' + r.title" @click="remove(r)"><X :size="14" /></button>
      </div>
    </div>
  </div>
</template>
<style scoped>
.contexts {
  position: relative;
  flex-shrink: 0;
  margin-left: auto;
}
.context-toggle,
.context-line,
.context-line button {
  display: flex;
  align-items: center;
  gap: 0.45rem;
}
.context-toggle {
  font-size: 0.8rem;
  color: var(--muted);
}
.context-toggle span {
  font-variant-numeric: tabular-nums;
  color: var(--accent);
}
.context-menu {
  position: absolute;
  right: 0;
  z-index: 3;
  width: min(310px, 80vw);
  max-height: 340px;
  overflow: auto;
  border: 1px solid var(--border);
  background: var(--surface);
  border-radius: 10px;
  padding: 0.45rem;
  box-shadow: 0 12px 32px #182f3524;
}
.context-line {
  padding: 0.3rem 0.25rem;
  border-bottom: 1px solid var(--border);
}
.context-line:last-child {
  border: 0;
}
.context-line a {
  flex: 1;
  min-width: 0;
  padding: 0.2rem;
}
.context-line small,
.context-line strong {
  display: block;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.context-line small {
  font-size: 0.68rem;
  text-transform: uppercase;
}
.context-line strong {
  font-size: 0.86rem;
}
.context-line button {
  padding: 0.4rem;
}
</style>
