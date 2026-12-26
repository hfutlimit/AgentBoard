<script setup lang="ts">
import { computed, onUnmounted, ref } from 'vue'
import { ClipboardCheck, CalendarDays, ChevronRight } from 'lucide-vue-next'
import { useRoute, useRouter } from 'vue-router'
import { api, offlineOwner, QueuedWrite } from '../api'
import { onDelivered } from '../shared/offlineQueue'
import { queues, todayQueues, useToday } from './queues'
import { label, reasons, transitions, useResource, write, type WorkItem } from '../workspace/board'

type Row = WorkItem & { project_name?: string; status_reason?: string }
const emit = defineEmits<{ changed: [] }>()
const route = useRoute(),
  router = useRouter(),
  day = useToday()
const docStates: Record<string, string> = { draft: '草稿', approved: '已批准', cancelled: '已取消' }
const tabs = [...queues, { id: 'documents', name: '最近文档' }]
const current = computed(
  () => [...tabs, ...todayQueues].find((t) => t.id === route.query.queue) || tabs[0]
)
const tab = computed(() => current.value.id)
const docs = computed(() => tab.value === 'documents')
const counts = useResource(
  () => day.value,
  (signal) =>
    api<Record<string, number>>('/api/work-items/today-counts?day=' + day.value, { signal })
)
const list = useResource(
  () => tab.value + day.value,
  async (signal) => {
    const path = docs.value
      ? '/api/documents?summary=true&limit=8&sort_by=updated_at&sort_order=desc'
      : '/api/work-items/tasks?limit=8&day=' + day.value + '&queue=' + tab.value
    const result = await api<Row[] | { items: Row[]; total: number }>(path, { signal })
    return Array.isArray(result) ? { items: result, total: result.length } : result
  }
)
const edit = ref<number>(),
  status = ref(''),
  reason = ref(''),
  due = ref(''),
  busy = ref(false),
  message = ref('')
function choose(queue: string) {
  edit.value = undefined
  message.value = ''
  void router.replace({ query: { ...route.query, queue } })
}
function open(row: Row) {
  edit.value = row.id
  status.value = row.status
  reason.value = ''
  due.value = row.due_date?.slice(0, 10) || ''
  message.value = ''
}
function refresh() {
  void counts.reload()
  void list.reload()
  emit('changed')
}
onUnmounted(
  onDelivered((e) => {
    if (offlineOwner() === e.owner && e.path.startsWith('/api/tasks/')) refresh()
  })
)
async function save(row: Row) {
  if (busy.value) return
  busy.value = true
  const patch: Record<string, unknown> = {}
  if (status.value !== row.status) {
    patch.status = status.value
    if (reasons[status.value]) patch.status_reason = reason.value
  }
  if (due.value !== (row.due_date?.slice(0, 10) || '')) patch.due_date = due.value || null
  try {
    if (Object.keys(patch).length) {
      await write('/api/tasks/' + row.id, 'PATCH', patch)
      message.value = '已更新任务 #' + row.id
      refresh()
    }
    edit.value = undefined
  } catch (e) {
    message.value = (e as Error).message
    if (e instanceof QueuedWrite) edit.value = undefined
  } finally {
    busy.value = false
  }
}
</script>
<template>
  <section class="panel queue" aria-label="今日待办">
    <div class="section-head">
      <h2><CalendarDays :size="19" />今日待办</h2>
      <small class="muted">{{ day }}</small>
    </div>
    <div class="today">
      <button
        :disabled="busy"
        v-for="t in todayQueues"
        :key="t.id"
        :aria-pressed="t.id === tab"
        @click="choose(t.id)"
      >
        <strong>{{ counts.data.value?.[t.id] ?? '–' }}</strong
        >{{ t.name }}
      </button>
    </div>
    <p v-if="counts.error.value" role="alert">
      {{ counts.error.value }} <button @click="counts.reload">重试</button>
    </p>
    <div class="section-head">
      <h2>
        <ClipboardCheck :size="19" />{{
          todayQueues.some((t) => t.id === tab) ? current.name : '我的工作队列'
        }}
      </h2>
      <RouterLink
        class="text-btn"
        :to="docs ? '/documents' : { path: '/tasks', query: { queue: tab } }"
      >
        {{
          docs
            ? '全部文档'
            : '查看全部' + (list.data.value ? ' ' + list.data.value.total + ' 项' : '')
        }}
        ›
      </RouterLink>
    </div>
    <div class="filters">
      <button
        :disabled="busy"
        v-for="t in tabs"
        :key="t.id"
        :aria-pressed="tab === t.id"
        @click="choose(t.id)"
      >
        {{ t.name }}
      </button>
    </div>
    <p v-if="message" role="status">{{ message }}</p>
    <p v-if="list.loading.value" class="muted" role="status">正在读取…</p>
    <p v-else-if="list.error.value" role="alert" class="error">
      {{ list.error.value }} <button @click="list.reload">重试</button>
    </p>
    <p v-else-if="!list.data.value?.items.length" class="muted">这个队列里暂时没有工作项。</p>
    <ul v-else>
      <li v-for="r in list.data.value.items" :key="r.id">
        <div class="line">
          <RouterLink
            :to="{
              path: '/project/' + r.project_id + (docs ? '/documents/' : '/tasks/') + r.id,
              state: { boardReturn: route.fullPath }
            }"
          >
            <small>#{{ r.id }}</small>
            <div>
              <strong>{{ r.title }}</strong>
              <small class="meta"
                >{{ r.project_name
                }}{{ r.due_date ? ' · ' + r.due_date.slice(0, 10) + ' 截止' : '' }}</small
              >
              <small v-if="r.blocked_by?.length" class="meta"
                >等待 #{{ r.blocked_by[0].task_id }} {{ r.blocked_by[0].title }}</small
              >
              <small v-else-if="r.status_reason && r.status === 'blocked'" class="meta">{{
                reasons.blocked[r.status_reason] || r.status_reason
              }}</small>
            </div>
            <span>{{ docs ? docStates[r.status] || label(r.status) : label(r.status) }}</span>
            <ChevronRight :size="14" />
          </RouterLink>
          <button v-if="!docs" :aria-label="'调整任务 #' + r.id" :disabled="busy" @click="open(r)">
            调整
          </button>
        </div>
        <form v-if="edit === r.id" @submit.prevent="save(r)">
          <label
            >状态<select v-model="status" @change="reason = ''">
              <option v-for="s in [r.status, ...(transitions[r.status] || [])]" :key="s" :value="s">
                {{ label(s) }}
              </option>
            </select></label
          >
          <label v-if="status !== r.status && reasons[status]"
            >原因<select v-model="reason" required>
              <option disabled value="">选择原因</option>
              <option v-for="(text, value) in reasons[status]" :key="value" :value="value">
                {{ text }}
              </option>
            </select></label
          >
          <label>截止日期<input type="date" v-model="due" /></label>
          <button class="primary" :disabled="busy">保存</button>
          <button type="button" :disabled="busy" @click="edit = undefined">取消</button>
        </form>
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

.today {
  display: grid;
  grid-template-columns: repeat(5, minmax(0, 1fr));
  gap: 6px;
  margin: 12px 0 20px;
}
.today button {
  background: var(--bg);
  color: var(--muted);
  padding: 8px 2px;
  font-size: 0.8rem;
  border: 1px solid transparent;
}
.today strong {
  display: block;
  font-size: 1.32rem;
  color: var(--accent);
}
.today button:first-child strong {
  color: #be542e;
}
.today button[aria-pressed='true'] {
  border-color: var(--accent);
  background: var(--accent-soft);
}
.line,
.line a,
form {
  display: flex;
  gap: 8px;
  align-items: center;
}
.line {
  border-top: 1px solid var(--border);
  padding: 9px 0;
}
.line a {
  flex: 1;
  min-width: 0;
}
.line a div {
  flex: 1;
  overflow-wrap: anywhere;
}
.line strong {
  font-size: 0.94rem;
  font-weight: 580;
}
.line button {
  font-size: 0.8rem;
  padding: 5px 9px;
}
.line span,
.line small {
  color: var(--muted);
  font-size: 0.8rem;
  white-space: nowrap;
}
.line .meta {
  display: block;
  white-space: normal;
}
form {
  flex-wrap: wrap;
  align-items: end;
  margin-bottom: 12px;
}
form label {
  display: grid;
  gap: 3px;
  font-size: 0.82rem;
}
@media (max-width: 520px) {
  .today {
    grid-template-columns: repeat(3, 1fr);
  }
  .line svg {
    display: none;
  }
  .line button {
    min-height: 40px;
  }
  .section-head {
    flex-wrap: wrap;
  }
}
</style>
