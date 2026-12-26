<script setup lang="ts">
import { onMounted, onUnmounted, ref } from 'vue'
import { useCreationDraft } from '../shared/useCreationDraft'
import { api, QueuedWrite } from '../api'
import {
  items,
  names,
  priorities,
  projectMembers,
  typeLabels,
  write,
  displayError,
  useResource,
  type Kind,
  type WorkItem,
  type Member
} from './board'
import { tags } from './listFilters'
const props = defineProps<{
  kind: Kind
  path: string
  project: number
  existing?: WorkItem
  chooseStory?: boolean
}>()
const emit = defineEmits<{ saved: [item: WorkItem]; close: [] }>()
const dialog = ref<HTMLDialogElement>()
const init = props.existing
const title = ref(init?.title || ''),
  description = ref(init?.description || ''),
  goal = ref(init?.goal || '')
const spec = ref(init?.spec || ''),
  priority = ref(init?.priority || 'medium'),
  type = ref(init?.type || 'dev')
const design = ref(init?.needs_design ?? true),
  date = ref(init?.due_date?.slice(0, 10) || '')
const start = ref(init?.start_date?.slice(0, 10) || ''),
  end = ref(init?.end_date?.slice(0, 10) || '')
const busy = ref(false),
  error = ref('')
const parentStory = ref<number>(),
  storySearch = ref('')
const assignee = ref<number | null>(init?.assignee_id ?? null),
  sprint = ref<number | null>(init?.sprint_id ?? null)
const initialTags = init ? tags(init).join('，') : ''
const tagText = ref(initialTags),
  estimate = ref<number | ''>(init?.estimate ?? '')
const {
  data: choices,
  error: choicesError,
  reload: retryChoices
} = useResource(
  () => String(props.kind),
  async (signal) => {
    if (props.kind !== 'tasks') return { members: [] as Member[], sprints: [] as WorkItem[] }
    const base = '/api/projects/' + props.project
    const [people, iterations] = await Promise.all([
      projectMembers(props.project, signal),
      api<WorkItem[] | { items: WorkItem[] }>(base + '/sprints?limit=200', { signal })
    ])
    return { members: people, sprints: items(iterations) }
  }
)
const {
  data: stories,
  error: storyError,
  reload: loadStories
} = useResource(
  () => String(props.chooseStory),
  async (signal) =>
    props.chooseStory
      ? (
          await api<{ items: WorkItem[] }>(
            `/api/projects/${props.project}/kanban?include_all=true`,
            { signal }
          )
        ).items
      : []
)
const { notice, failed, discard, finish } = useCreationDraft(
  () => 'tasks:' + props.project + ':' + props.path,
  {
    title,
    description,
    spec,
    date,
    type,
    priority,
    parentStory,
    assignee,
    sprint,
    tagText,
    estimate
  },
  !init && props.kind === 'tasks'
)
const compact = ref(
  !init && props.kind === 'tasks' && window.matchMedia('(max-width: 680px)').matches
)
function close() {
  if (!busy.value && (!failed.value || confirm('草稿无法保存，仍然离开？'))) emit('close')
}
let mounted = true
onMounted(() => dialog.value?.showModal())
onUnmounted(() => {
  mounted = false
})
async function save() {
  if (busy.value || !title.value.trim()) return
  error.value = ''
  busy.value = true
  const body: Record<string, unknown> = { title: title.value.trim() }
  if (props.kind === 'sprints')
    Object.assign(body, {
      goal: goal.value,
      start_date: start.value || null,
      end_date: end.value || null
    })
  else body.description = description.value
  if (props.kind === 'stories') body.needs_design = design.value
  if (props.kind === 'tasks') {
    Object.assign(body, {
      spec: spec.value,
      priority: priority.value,
      type: type.value,
      due_date: date.value || null
    })
    if (!init || assignee.value !== (init.assignee_id ?? null)) body.assignee_id = assignee.value
    if (!init || sprint.value !== (init.sprint_id ?? null)) body.sprint_id = sprint.value
    if (!init || tagText.value !== initialTags)
      body.labels = JSON.stringify([
        ...new Set(
          tagText.value
            .split(/[,，]/)
            .map((t) => t.trim())
            .filter(Boolean)
        )
      ])
    if (estimate.value !== '') body.estimate = estimate.value
    if (!init) body.project_id = props.project
  }
  try {
    const item = await write<WorkItem>(
      props.chooseStory ? `/api/stories/${parentStory.value}/tasks` : props.path,
      init ? 'PATCH' : 'POST',
      body
    )
    if (!init && props.kind === 'tasks') finish()
    if (mounted) emit('saved', item)
  } catch (e) {
    if (e instanceof QueuedWrite && !init && props.kind === 'tasks') {
      finish()
      if (mounted) emit('close')
    } else if (mounted) error.value = displayError(e)
  } finally {
    busy.value = false
  }
}
</script>
<template>
  <dialog ref="dialog" class="work-dialog" aria-labelledby="w-edit-title" @cancel.prevent="close">
    <form
      @submit.prevent="save"
      @keydown.ctrl.enter.prevent="($event.currentTarget as HTMLFormElement).requestSubmit()"
      @keydown.meta.enter.prevent="($event.currentTarget as HTMLFormElement).requestSubmit()"
    >
      <div class="head">
        <h2 id="w-edit-title">{{ existing ? '编辑' : '新建' }}{{ names[kind] }}</h2>
        <button type="button" aria-label="关闭" :disabled="busy" @click="close">×</button>
      </div>
      <label>
        标题
        <input v-model="title" autofocus required maxlength="300" autocomplete="off" />
      </label>
      <template v-if="chooseStory">
        <label>
          查找所属 Story
          <input type="search" v-model="storySearch" placeholder="按 Story 标题或编号搜索" />
        </label>
        <label>
          所属 Story
          <select v-model="parentStory" aria-label="所属 Story" required>
            <option disabled :value="undefined">选择一个 Story</option>
            <option
              v-for="s in stories?.filter((s) =>
                (s.title + ' #' + s.id).toLowerCase().includes(storySearch.trim().toLowerCase())
              )"
              :key="s.id"
              :value="s.id"
            >
              #{{ s.id }} · {{ s.title }}
            </option>
          </select>
        </label>
        <p v-if="storyError" class="error" role="alert">
          {{ storyError }}
          <button type="button" @click="loadStories">重试</button>
        </p>
        <p v-else-if="stories && !stories.length" class="muted">
          请先在项目 Epic 下创建一个 Story。
        </p>
      </template>
      <div v-if="notice" class="draft-state">
        <small :class="failed ? 'error' : 'muted'">{{ notice }}</small>
        <button type="button" @click="discard" :disabled="busy">丢弃草稿</button>
      </div>
      <button
        type="button"
        v-if="!existing && kind === 'tasks'"
        :aria-expanded="!compact"
        @click="compact = !compact"
      >
        {{ compact ? '展开描述、排期与指派' : '收起可选字段' }}
      </button>
      <div v-show="!compact" class="optional-fields">
        <label v-if="kind === 'sprints'">
          迭代目标
          <textarea v-model="goal" rows="3"></textarea>
        </label>
        <label v-else>
          描述
          <textarea v-model="description" rows="3"></textarea>
        </label>
        <div v-if="kind === 'tasks'" class="fieldgrid">
          <label>
            类型
            <select v-model="type" aria-label="类型">
              <option v-for="(text, key) in typeLabels" :value="key" :key="key">{{ text }}</option>
            </select>
          </label>
          <label>
            优先级
            <select v-model="priority" aria-label="优先级">
              <option v-for="(text, key) in priorities" :value="key" :key="key">{{ text }}</option>
            </select>
          </label>
          <label>
            截止日期
            <input v-model="date" type="date" />
          </label>
        </div>
        <label v-if="kind === 'tasks'">
          任务规范（Markdown）
          <textarea v-model="spec" rows="5"></textarea>
        </label>
        <details v-if="kind === 'tasks'" class="task-planning">
          <summary>排期与指派</summary>
          <div class="fieldgrid">
            <label>
              指派人
              <select v-model="assignee">
                <option :value="null">未指派</option>
                <option
                  v-if="assignee && !choices?.members.some((m) => m.user_id === assignee)"
                  :value="assignee"
                >
                  用户 #{{ assignee }}
                </option>
                <option v-for="m in choices?.members" :key="m.user_id" :value="m.user_id">
                  {{ m.username || '用户 #' + m.user_id }}
                </option>
              </select>
            </label>
            <label>
              所属迭代
              <select v-model="sprint">
                <option :value="null">未编入迭代</option>
                <option
                  v-if="sprint && !choices?.sprints.some((s) => s.id === sprint)"
                  :value="sprint"
                >
                  迭代 #{{ sprint }}
                </option>
                <option
                  v-for="s in choices?.sprints.filter(
                    (s) => s.status !== 'completed' || s.id === sprint
                  )"
                  :key="s.id"
                  :value="s.id"
                >
                  {{ s.title }}
                </option>
              </select>
            </label>
          </div>
          <div class="fieldgrid">
            <label>
              标签
              <input v-model="tagText" placeholder="多个标签用逗号分隔" />
            </label>
            <label>
              预估工作量
              <input type="number" v-model.number="estimate" step="0.25" min="0" />
            </label>
          </div>
          <p v-if="choicesError" class="error" role="alert">
            {{ choicesError }}
            <button type="button" @click="retryChoices">重试</button>
          </p>
        </details>
        <label v-if="kind === 'stories'" class="checkbox">
          <input v-model="design" type="checkbox" />
          需要设计任务
        </label>
        <div v-if="kind === 'sprints'" class="fieldgrid">
          <label>
            开始日期
            <input v-model="start" type="date" :max="end || undefined" />
          </label>
          <label>
            结束日期
            <input v-model="end" type="date" :min="start || undefined" />
          </label>
        </div>
      </div>
      <p v-if="error" role="alert" class="error">{{ error }}</p>
      <footer>
        <button type="button" :disabled="busy" @click="close">
          {{ !existing && kind === 'tasks' ? '暂时关闭' : '取消' }}
        </button>
        <button
          type="submit"
          class="primary"
          :disabled="busy || !title.trim() || (chooseStory && !parentStory)"
        >
          {{ busy ? '正在保存…' : '保存' }}
        </button>
      </footer>
    </form>
  </dialog>
</template>
<style scoped>
.optional-fields {
  display: grid;
  gap: 0.8rem;
  min-width: 0;
}
.draft-state {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: 0.4rem;
}
@media (max-width: 680px) {
  .work-dialog footer {
    position: sticky;
    bottom: -1.4rem;
    background: var(--surface);
    z-index: 1;
    padding: 0.8rem 0 calc(0.8rem + env(safe-area-inset-bottom));
    border-top: 1px solid var(--border);
  }
  footer button {
    flex: 1;
    min-height: 44px;
  }
}

.task-planning summary {
  font-size: 0.88rem;
  font-weight: 600;
}
.task-planning .fieldgrid {
  margin-top: 0.65rem;
}
</style>
