<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { ClipboardCheck, BookOpenText, ListTodo } from 'lucide-vue-next'
import { useRoute } from 'vue-router'
import { api, profile } from '../api'
import { statusNames } from './types'
const route = useRoute()
const queueStates: Record<string, string> = { ...statusNames, draft: '草稿', approved: '已批准' }
const tabs = [
  { id: 'active', name: '进行中' },
  { id: 'mine', name: '分配给我' },
  { id: 'review', name: '待评审' },
  { id: 'blocked', name: '受阻' },
  { id: 'documents', name: '最近文档' }
]
type Row = {
  id: number
  title: string
  status: string
  project_id: number
  priority?: string
  updated_at?: string
}
const tab = ref('mine'),
  rows = ref<Row[]>([]),
  busy = ref(false),
  error = ref(''),
  retry = ref(0)
const bugs = computed(() => route.path === '/bugs'),
  docs = computed(() => tab.value === 'documents')
watch(
  [tab, bugs, () => profile.value?.id, retry],
  async (_, __, cleanup) => {
    const ctl = new AbortController()
    cleanup(() => ctl.abort())
    busy.value = true
    error.value = ''
    try {
      const q = new URLSearchParams({ limit: '8', sort_by: 'updated_at', sort_order: 'desc' })
      if (docs.value) q.set('summary', 'true')
      if (bugs.value) q.set('type', 'bug')
      if (tab.value === 'mine') {
        if (!profile.value) {
          rows.value = []
          return
        }
        q.set('assignee_id', String(profile.value.id))
        for (const s of ['todo', 'in_progress', 'in_review', 'blocked']) q.append('status', s)
      }
      if (tab.value === 'review') q.set('status', 'in_review')
      if (tab.value === 'blocked') q.set('status', 'blocked')
      if (tab.value === 'active') q.set('status', 'in_progress')
      const res = await api<Row[] | { items: Row[] }>(
        (docs.value ? '/api/documents?' : '/api/tasks/search?') + q,
        { signal: ctl.signal }
      )
      rows.value = Array.isArray(res) ? res : res.items
    } catch (e) {
      if (!ctl.signal.aborted) error.value = (e as Error).message
    } finally {
      if (!ctl.signal.aborted) busy.value = false
    }
  },
  { immediate: true }
)
</script>
<template>
  <section class="panel queue">
    <div class="section-head">
      <h2>
        <ClipboardCheck :size="19" />
        {{ bugs ? '缺陷处理' : '我的工作队列' }}
      </h2>
      <RouterLink class="text-btn" :to="docs ? '/documents' : '/tasks'">
        {{ docs ? '全部文档' : '全部任务' }} ›
      </RouterLink>
    </div>
    <div class="filters">
      <button
        v-for="t in tabs.filter((t) => !bugs || t.id !== 'documents')"
        :key="t.id"
        :aria-pressed="tab === t.id"
        @click="tab = t.id"
      >
        {{ t.name }}
      </button>
    </div>
    <p v-if="busy" class="muted" role="status">正在读取…</p>
    <p v-else-if="error" role="alert" class="error">
      {{ error }}
      <button @click="retry++">重试</button>
    </p>
    <p v-else-if="!rows.length" class="muted">
      {{ docs ? '尚无可阅读的文档。' : '这个队列里暂时没有工作项。' }}
    </p>
    <ul v-else>
      <li v-for="r in rows" :key="r.id">
        <RouterLink
          :to="
            docs
              ? '/project/' + r.project_id + '/documents/' + r.id
              : '/project/' + r.project_id + '/tasks/' + r.id
          "
        >
          <component :is="docs ? BookOpenText : ListTodo" :size="16" />
          <small>#{{ r.id }}</small>
          <strong>{{ r.title }}</strong>
          <span>{{ queueStates[r.status] || r.status }}</span>
        </RouterLink>
      </li>
    </ul>
  </section>
</template>
<style scoped>
.queue {
  margin-bottom: 18px;
}
.queue h2 {
  display: flex;
  align-items: center;
  gap: 8px;
}
.queue h2 svg {
  color: var(--accent);
}
.queue ul {
  list-style: none;
  margin: 0;
  padding: 0;
}
.queue li a {
  display: flex;
  gap: 10px;
  align-items: center;
  padding: 10px 2px;
  border-top: 1px solid var(--border);
}
.queue li svg {
  color: var(--accent);
  flex-shrink: 0;
}
.queue li strong {
  font-size: 0.95rem;
  font-weight: 580;
}
.queue li span {
  margin-left: auto;
  white-space: nowrap;
  color: var(--muted);
  font-size: 0.82rem;
}
</style>
