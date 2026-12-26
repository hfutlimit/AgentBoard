<script setup lang="ts">
import { useToday } from '../home/queues'
import { computed, ref, watch } from 'vue'
import { RouterLink, useRoute } from 'vue-router'
import { GripVertical, MoveRight } from 'lucide-vue-next'
import {
  displayError,
  entityLink,
  label,
  priorities,
  reasons,
  transitions,
  typeLabels,
  write,
  type WorkItem
} from './board'
const props = defineProps<{ rows: WorkItem[]; project: number; members: Record<string, string> }>()
const day = useToday()
const emit = defineEmits<{ changed: [ids: number[], patch: Partial<WorkItem>] }>()
const route = useRoute(),
  phase = Object.keys(transitions),
  drag = ref<number>(),
  over = ref(''),
  editing = ref<number>(),
  target = ref(''),
  reason = ref(''),
  busy = ref(false),
  message = ref(''),
  failure = ref('')
const lanes = computed(() =>
  phase.map((value) => ({ value, items: props.rows.filter((t) => t.status === value) }))
)
const current = computed(() => props.rows.find((t) => t.id === editing.value))
const moving = computed(() => props.rows.find((t) => t.id === drag.value))
function open(row: WorkItem, state = '') {
  if (busy.value) return
  editing.value = row.id
  target.value = state
  reason.value = ''
  message.value = ''
  failure.value = ''
}
watch(target, () => {
  reason.value = ''
})
function start(e: DragEvent, row: WorkItem) {
  if (busy.value) {
    e.preventDefault()
    return
  }
  drag.value = row.id
  e.dataTransfer?.setData('text/plain', String(row.id))
  if (e.dataTransfer) e.dataTransfer.effectAllowed = 'move'
}
function canDrop(state: string) {
  return !!moving.value && (transitions[moving.value.status] || []).includes(state)
}
function hover(e: DragEvent, state: string) {
  if (canDrop(state)) {
    e.preventDefault()
    over.value = state
    if (e.dataTransfer) e.dataTransfer.dropEffect = 'move'
  }
}
function drop(e: DragEvent, state: string) {
  e.preventDefault()
  const row = moving.value,
    ok = canDrop(state)
  drag.value = undefined
  over.value = ''
  if (!row || !ok) return
  open(row, state)
  if (!reasons[state]) void save()
}
async function save() {
  const row = current.value,
    state = target.value
  if (
    !row ||
    busy.value ||
    !(transitions[row.status] || []).includes(state) ||
    (reasons[state] && !reason.value)
  )
    return
  busy.value = true
  failure.value = ''
  try {
    const updated = await write<WorkItem>('/api/tasks/' + row.id + '/status', 'PUT', {
      status: state,
      status_reason: reason.value || undefined
    })
    emit('changed', [row.id], updated)
    editing.value = undefined
    message.value = '#' + row.id + ' 已移至“' + label(updated.status) + '”'
  } catch (e) {
    failure.value = displayError(e)
  } finally {
    busy.value = false
  }
}
function detail(id: number) {
  const ids = props.rows.map((t) => t.id),
    i = ids.indexOf(id),
    start = Math.max(0, i - 9)
  return {
    path: entityLink(props.project, 'tasks', id),
    state: {
      boardReturn: route.fullPath,
      contextProject: props.project,
      boardItems: ids.slice(start, start + 20)
    }
  }
}
</script>
<template>
  <section class="task-board" aria-label="任务看板">
    <form v-if="current" class="move-form" @submit.prevent="save">
      <div>
        <strong>流转任务 #{{ current.id }}</strong>
        <small>{{ current.title }}</small>
      </div>
      <select v-model="target" aria-label="看板目标状态" required>
        <option value="" disabled>目标状态</option>
        <option v-for="s in transitions[current.status]" :value="s" :key="s">{{ label(s) }}</option>
      </select>
      <select v-if="reasons[target]" v-model="reason" aria-label="看板状态原因" required>
        <option value="" disabled>选择原因</option>
        <option v-for="(n, k) in reasons[target]" :value="k" :key="k">{{ n }}</option>
      </select>
      <button
        type="submit"
        class="primary"
        :disabled="busy || !target || (!!reasons[target] && !reason)"
      >
        确认流转
      </button>
      <button type="button" :disabled="busy" @click="editing = undefined">取消</button>
    </form>
    <p v-if="failure" role="alert" class="error">{{ failure }}</p>
    <p v-if="message" role="status" class="notice">{{ message }}</p>
    <div class="task-lanes" tabindex="0" aria-label="按任务状态横向排列">
      <section
        v-for="lane in lanes"
        :key="lane.value"
        :class="[
          'task-lane',
          'lane-' + lane.value,
          { eligible: canDrop(lane.value), over: over === lane.value }
        ]"
        @dragover="hover($event, lane.value)"
        @drop="drop($event, lane.value)"
      >
        <header>
          <span :class="['status', lane.value]">{{ label(lane.value) }}</span>
          <strong>{{ lane.items.length }}</strong>
        </header>
        <article
          v-for="row in lane.items"
          :key="row.id"
          :draggable="!busy"
          @dragstart="start($event, row)"
          @dragend="
            () => {
              drag = undefined
              over = ''
            }
          "
        >
          <div class="card-meta">
            <small>{{ typeLabels[row.type || ''] || '任务' }} #{{ row.id }}</small>
            <GripVertical :size="15" aria-hidden="true" />
          </div>
          <RouterLink :to="detail(row.id)">{{ row.title }}</RouterLink>
          <div class="task-info">
            <small>{{
              row.assignee_id ? members[row.assignee_id] || '成员 #' + row.assignee_id : '未指派'
            }}</small>
            <small
              v-if="row.due_date"
              :class="{ late: row.status !== 'done' && row.due_date.slice(0, 10) < day }"
            >
              {{ row.status !== 'done' && row.due_date.slice(0, 10) < day ? '逾期 · ' : '截止 '
              }}{{ row.due_date.slice(0, 10) }}
            </small>
          </div>
          <RouterLink
            v-for="pre in row.blocked_by"
            :key="pre.task_id"
            class="prerequisite"
            :to="detail(pre.task_id)"
            >等待 #{{ pre.task_id }} {{ pre.title }} ↗</RouterLink
          >
          <footer>
            <small>{{ priorities[row.priority || 'medium'] }}优先级</small>
            <button :aria-label="'流转 ' + row.title" :disabled="busy" @click="open(row)">
              <MoveRight :size="15" />
              流转
            </button>
          </footer>
        </article>
        <p v-if="!lane.items.length" class="quiet">暂无任务</p>
      </section>
    </div>
  </section>
</template>
<style scoped>
.task-info {
  display: flex;
  flex-wrap: wrap;
  justify-content: space-between;
  gap: 0.4rem;
  color: var(--muted);
}
.task-info .late {
  color: var(--text);
  border-bottom: 2px solid #d17039;
}
.task-board .prerequisite {
  display: block;
  padding: 0.4rem;
  background: var(--accent-soft);
  font-size: 0.82rem;
  color: var(--accent);
  overflow-wrap: anywhere;
}

.task-board .notice {
  margin: 0;
  padding: 0.4rem 0.65rem;
  font-size: 0.82rem;
}
.task-board {
  display: grid;
  gap: 0.65rem;
  min-width: 0;
}
.task-lanes {
  display: grid;
  grid-auto-flow: column;
  grid-auto-columns: minmax(190px, 1fr);
  overflow-x: auto;
  gap: 0.65rem;
  scroll-snap-type: x proximity;
  padding-bottom: 0.55rem;
  align-items: stretch;
}
.task-lane {
  padding: 0.7rem;
  background: var(--bg);
  border: 1px solid var(--border);
  border-radius: 0.55rem;
  min-width: 0;
  scroll-snap-align: start;
}
.task-lane.eligible {
  outline: 1px dashed var(--accent);
  outline-offset: -3px;
}
.task-lane.over {
  background: var(--accent-soft);
}
header,
.card-meta,
footer,
.move-form {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 0.5rem;
}
.task-lane article {
  display: grid;
  gap: 0.5rem;
  border: 1px solid var(--border);
  border-radius: 0.45rem;
  background: var(--surface);
  padding: 0.7rem;
  margin-top: 0.6rem;
  cursor: grab;
}
.task-lane article:active {
  cursor: grabbing;
}
.task-lane a {
  font-weight: 650;
  color: var(--text);
  text-decoration: none;
  overflow-wrap: anywhere;
}
.card-meta,
.task-lane small,
.quiet {
  font-size: 0.75rem;
  color: var(--muted);
}
footer button {
  display: inline-flex;
  align-items: center;
  gap: 0.25rem;
  font-size: 0.75rem;
}
.move-form {
  flex-wrap: wrap;
  background: var(--bg);
  padding: 0.65rem;
  border-radius: 0.45rem;
}
.move-form small {
  display: block;
}
.quiet {
  text-align: center;
  padding: 1rem 0;
}
</style>
