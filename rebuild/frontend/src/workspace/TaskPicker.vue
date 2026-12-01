<script setup lang="ts">
import { computed, onScopeDispose, ref, watch } from 'vue'
import { Search } from 'lucide-vue-next'
import { api } from '../api'
import { items, label, useResource, type WorkItem } from './board'
const props = defineProps<{ project: number; exclude?: number[]; caption: string }>()
const chosen = defineModel<WorkItem | null>({ required: true })
const query = ref(''),
  term = ref(''),
  open = ref(false),
  limit = ref(12)
let timer: ReturnType<typeof setTimeout>
watch(query, (q) => {
  clearTimeout(timer)
  timer = setTimeout(() => {
    term.value = q.trim()
    limit.value = 12
  }, 180)
})
onScopeDispose(() => clearTimeout(timer))
const { data, loading, error, reload } = useResource(
  () => JSON.stringify([open.value, term.value, limit.value]),
  async (signal) => {
    if (!open.value) return []
    const id = /^#(\d+)$/.exec(term.value)
    if (id) {
      const row = await api<WorkItem>('/api/tasks/' + id[1], { signal })
      return row.project_id === props.project ? [row] : []
    }
    const params = new URLSearchParams({
      project_id: String(props.project),
      limit: String(limit.value),
      q: term.value
    })
    return items(await api<WorkItem[] | { items: WorkItem[] }>('/api/tasks?' + params, { signal }))
  }
)
const visible = computed(() => (data.value || []).filter((t) => !props.exclude?.includes(t.id)))
function choose(t: WorkItem) {
  chosen.value = t
  open.value = false
  query.value = ''
}
</script>
<template>
  <div class="picker">
    <label>
      {{ caption }}
      <button type="button" class="pick" :aria-expanded="open" @click="open = !open">
        <Search :size="15" />
        {{ chosen ? '#' + chosen.id + ' · ' + chosen.title : '搜索并选择任务' }}
      </button>
    </label>
    <div v-if="open" class="pick-list">
      <input
        v-model="query"
        type="search"
        :aria-label="'搜索' + caption"
        placeholder="标题、关键词或 #编号"
        @keydown.esc.prevent="open = false"
      />
      <small v-if="loading" role="status">正在搜索…</small>
      <p v-else-if="error" role="alert">
        {{ error }}
        <button type="button" @click="reload">重试</button>
      </p>
      <p v-else-if="!visible.length">没有匹配任务。</p>
      <button type="button" v-for="t in visible" :key="t.id" class="choice" @click="choose(t)">
        <span>
          <small>#{{ t.id }}</small>
          {{ t.title }}
        </span>
        <small>{{ label(t.status) }}</small>
      </button>
      <button
        type="button"
        v-if="data && data.length === limit && limit < 200"
        @click="limit = Math.min(200, limit + 30)"
      >
        更多结果
      </button>
    </div>
  </div>
</template>
<style scoped>
.picker {
  min-width: 0;
}
.pick,
.choice {
  display: flex;
  align-items: center;
  gap: 0.45rem;
  text-align: left;
}
.pick-list {
  display: grid;
  gap: 0.35rem;
  max-height: 18rem;
  overflow: auto;
  padding: 0.5rem;
  border: 1px solid var(--border);
  border-radius: 0.5rem;
}
.choice {
  justify-content: space-between;
  min-width: 0;
}
.choice span {
  overflow-wrap: anywhere;
}
.choice small {
  color: var(--muted);
}
.picker small {
  font-size: 0.75rem;
}
</style>
