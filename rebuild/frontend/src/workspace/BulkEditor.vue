<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { api } from '../api'
import {
  displayError,
  items,
  label,
  priorities,
  reasons,
  transitions,
  typeLabels,
  useResource,
  write,
  type WorkItem
} from './board'
const props = defineProps<{
  selected: WorkItem[]
  project: number
  members: Record<string, string>
}>()
const emit = defineEmits<{
  clear: []
  applied: [ids: number[], patch: Partial<WorkItem> | null]
  created: [rows: WorkItem[]]
}>()
const action = ref('priority'),
  value = ref(''),
  reason = ref(''),
  busy = ref(false),
  message = ref(''),
  errors = ref<string[]>([]),
  confirm = ref(false)
const actions: Record<string, string> = {
  priority: '优先级',
  status: '状态',
  assignee: '指派人',
  due: '截止日期',
  type: '类型',
  sprint: '所属迭代',
  copy: '复制任务',
  delete: '删除任务'
}
const {
  data: sprints,
  error: sprintErr,
  reload
} = useResource(
  () => action.value,
  async (signal) =>
    action.value === 'sprint'
      ? items(
          await api<WorkItem[] | { items: WorkItem[] }>(
            `/api/projects/${props.project}/sprints?limit=200`,
            { signal }
          )
        )
      : []
)
const allowed = computed(() =>
  Object.fromEntries(
    Object.keys(transitions)
      .filter(
        (s) =>
          props.selected.every((t) => t.status === s || transitions[t.status]?.includes(s)) &&
          props.selected.some((t) => t.status !== s)
      )
      .map((s) => [s, label(s)])
  )
)
const options = computed<Record<string, string>>(() => {
  switch (action.value) {
    case 'priority':
      return priorities
    case 'status':
      return allowed.value
    case 'assignee':
      return { none: '清除指派', ...props.members }
    case 'type':
      return typeLabels
    case 'sprint':
      return {
        none: '移回待办',
        ...Object.fromEntries(
          (sprints.value || [])
            .filter(
              (s) => s.status !== 'completed' || props.selected.every((t) => t.sprint_id === s.id)
            )
            .map((s) => [s.id, s.title])
        )
      }
    default:
      return {}
  }
})
watch(action, () => {
  value.value = ''
  reason.value = ''
  confirm.value = false
})
watch(value, () => {
  reason.value = ''
  confirm.value = false
})
watch(
  () => props.selected.map((t) => t.id).join(','),
  () => {
    confirm.value = false
  }
)
const requiresReason = computed(() => action.value === 'status' && !!reasons[value.value])
const isCommand = computed(() => action.value === 'delete' || action.value === 'copy')
const ready = computed(
  () =>
    props.selected.length &&
    !busy.value &&
    (isCommand.value || value.value) &&
    (!requiresReason.value || reason.value)
)
function patch(): Partial<WorkItem> {
  switch (action.value) {
    case 'assignee':
      return { assignee_id: value.value === 'none' ? null : Number(value.value) }
    case 'sprint':
      return { sprint_id: value.value === 'none' ? null : Number(value.value) }
    case 'due':
      return { due_date: value.value === 'none' ? null : value.value }
    case 'status':
      return { status: value.value }
    case 'priority':
      return { priority: value.value }
    case 'type':
      return { type: value.value }
    default:
      return {}
  }
}
async function run() {
  if (!ready.value) return
  const removing = action.value === 'delete'
  if (removing && !confirm.value) {
    confirm.value = true
    return
  }
  const selection = [...props.selected],
    ids = selection.map((t) => t.id)
  busy.value = true
  errors.value = []
  message.value = ''
  try {
    if (action.value === 'copy') {
      const copies: WorkItem[] = []
      for (const [i, row] of selection.entries()) {
        message.value = '正在复制 ' + (i + 1) + ' / ' + selection.length
        try {
          copies.push(
            await write<WorkItem>(
              row.story_id ? '/api/stories/' + row.story_id + '/tasks' : '/api/tasks',
              'POST',
              {
                project_id: props.project,
                story_id: row.story_id,
                title: row.title.slice(0, 294) + ' (副本)',
                type: row.type,
                priority: row.priority,
                spec: row.spec,
                description: row.description,
                labels: row.labels,
                sprint_id: row.sprint_id
              }
            )
          )
        } catch (e) {
          errors.value.push('#' + row.id + ' · ' + displayError(e))
        }
      }
      message.value = '已复制 ' + copies.length + ' 项'
      emit('created', copies)
      emit('clear')
      return
    }
    const change = patch()
    type Answer = {
      updated?: { task_id: number }[]
      deleted?: { task_id: number }[]
      errors: { task_id: number; error: string }[]
    }
    const answer = await write<Answer>(
      '/api/tasks/bulk-' + (removing ? 'delete' : 'update'),
      'POST',
      { task_ids: ids, ...change, status_reason: requiresReason.value ? reason.value : undefined }
    )
    const successful = (answer.updated || answer.deleted || []).map((r) => r.task_id)
    errors.value = (answer.errors || []).map((r) => '#' + r.task_id + ' · ' + r.error)
    message.value = (removing ? '已删除 ' : '已更新 ') + successful.length + ' 项'
    emit('applied', successful, removing ? null : change)
    confirm.value = false
  } catch (e) {
    errors.value = [displayError(e)]
  } finally {
    busy.value = false
  }
}
</script>
<template>
  <div v-if="selected.length || message || errors.length" class="bulk">
    <form v-if="selected.length" class="bulk-form" @submit.prevent="run">
      <strong>已选 {{ selected.length }} 项</strong>
      <select v-model="action" aria-label="批量操作" :disabled="busy">
        <option v-for="(n, k) in actions" :key="k" :value="k">{{ n }}</option>
      </select>
      <template v-if="action === 'due'">
        <input
          :value="value === 'none' ? '' : value"
          aria-label="批量截止日期"
          type="date"
          @input="value = ($event.target as HTMLInputElement).value"
        />
        <button type="button" :aria-pressed="value === 'none'" @click="value = 'none'">
          清除日期
        </button>
      </template>
      <select v-else-if="!isCommand" v-model="value" :aria-label="'目标' + actions[action]">
        <option value="" disabled>选择{{ actions[action] }}</option>
        <option v-for="(n, k) in options" :key="k" :value="k">{{ n }}</option>
      </select>
      <select v-if="requiresReason" v-model="reason" aria-label="批量状态原因">
        <option disabled value="">选择原因</option>
        <option v-for="(n, k) in reasons[value]" :key="k" :value="k">{{ n }}</option>
      </select>
      <button :class="action === 'delete' ? 'danger' : 'primary'" :disabled="!ready">
        {{ busy ? '提交中…' : confirm ? '确认删除 ' + selected.length + ' 项' : '应用到所选任务' }}
      </button>
      <button type="button" :disabled="busy" @click="$emit('clear')">取消选择</button>
    </form>
    <p v-if="confirm" role="alert">选中的 {{ selected.length }} 个任务及其关联数据将被删除。</p>
    <p v-if="sprintErr && action === 'sprint'" role="alert">
      {{ sprintErr }}
      <button @click="reload">重试</button>
    </p>
    <p v-if="message" role="status">
      {{ message }}
      <button
        aria-label="关闭操作反馈"
        @click="
          () => {
            message = ''
            errors = []
          }
        "
      >
        ×
      </button>
    </p>
    <ul v-if="errors.length" role="alert">
      <li v-for="s in errors" :key="s">{{ s }}</li>
    </ul>
  </div>
</template>
<style scoped>
.bulk {
  border: 1px solid var(--border);
  border-left: 3px solid var(--accent);
  border-radius: 0.45rem;
  padding: 0.65rem 0.85rem;
  background: var(--surface);
}
.bulk-form {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 0.5rem;
}
.bulk-form strong {
  font-size: 0.85rem;
  color: var(--accent);
}
.bulk p,
.bulk ul {
  margin: 0.35rem 0;
  font-size: 0.85rem;
}
</style>
