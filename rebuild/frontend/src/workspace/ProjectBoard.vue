<script setup lang="ts">
import { computed, onScopeDispose, ref, watch } from 'vue'
import { RouterLink, useRouter } from 'vue-router'
import { CircleCheck, CircleDot, Inbox, Layers3, Plus, Search } from 'lucide-vue-next'
import { useToday } from '../home/queues'
import { api, profile } from '../api'
import {
  useResource,
  items,
  label,
  entityLink,
  displayError,
  updateRows,
  write,
  type WorkItem,
  type Project,
  type Kind
} from './board'
import WorkList from './WorkList.vue'
import ItemEditor from './ItemEditor.vue'
import { useWorkKeys } from './useWorkKeys'
const props = defineProps<{ project: Project; section: string }>()
const router = useRouter(),
  base = `/api/projects/${props.project.id}`
const all = ref(false),
  editor = ref<Kind>(),
  pending = ref(false),
  failure = ref(''),
  extra = ref<WorkItem[]>([]),
  offset = ref(0),
  lastSize = ref(0)
watch(
  () => router.currentRoute.value.query.create,
  (value) => {
    if (props.section !== 'backlog' || value !== '1') return
    editor.value = 'tasks'
    const { create, ...query } = router.currentRoute.value.query
    void router.replace({ query })
  },
  { immediate: true }
)
const viewKey = () => `ab:board-view:${profile.value?.id || 'session'}:${props.project.id}`
const query = ref(''),
  phase = ref('')
const kanbanSearch = ref<HTMLInputElement>()
useWorkKeys((key, event) => {
  if (key === 'v') {
    event.preventDefault()
    void router.push(
      '/project/' + props.project.id + '/' + (props.section === 'kanban' ? 'backlog' : 'kanban')
    )
    return
  }
  if (props.section === 'kanban' && (key === '/' || key === 's')) {
    event.preventDefault()
    kanbanSearch.value?.focus()
    return
  }
  if (key === 'n') {
    const next =
      props.section === 'overview' || props.section === 'epics'
        ? 'epics'
        : props.section === 'sprints'
          ? 'sprints'
          : props.section === 'backlog'
            ? 'tasks'
            : null
    if (next) {
      event.preventDefault()
      editor.value = next
    }
  }
})
const listScope = ref('all')
try {
  listScope.value = sessionStorage.getItem(viewKey() + ':scope') || 'all'
} catch {
  /* Optional browser storage. */
}
watch(listScope, (scope) => {
  try {
    sessionStorage.setItem(viewKey() + ':scope', scope)
  } catch {
    /* Optional browser storage. */
  }
})
if (props.section === 'kanban') {
  try {
    const saved = JSON.parse(sessionStorage.getItem(viewKey()) || '{}')
    query.value = saved.query || ''
    phase.value = saved.phase || ''
    all.value = !!saved.all
  } catch {
    /* Invalid old filter data. */
  }
  watch([query, phase, all], () => {
    try {
      sessionStorage.setItem(
        viewKey(),
        JSON.stringify({ query: query.value, phase: phase.value, all: all.value })
      )
    } catch {
      /* Optional browser storage. */
    }
  })
}
const icons = [Layers3, CircleDot, CircleCheck, Inbox]
interface Stats {
  total_tasks?: number
  done_tasks?: number
  active_tasks?: number
  backlog_tasks?: number
  total?: number
  done?: number
  active?: number
  backlog?: number
  daily_created?: { day: string; count: number }[]
  daily_done?: { day: string; count: number }[]
}
interface Board {
  columns: Record<string, WorkItem[]>
  items: WorkItem[]
}
const day = useToday()
interface State {
  stats?: Stats
  board?: Board
  list: WorkItem[]
}
const title = computed(
  () =>
    ({
      overview: '项目概览',
      kanban: '项目看板',
      epics: 'Epics',
      backlog: '工作项',
      sprints: '迭代'
    })[props.section]
)
const listKind = computed<Kind>(() =>
  props.section === 'backlog' ? 'tasks' : props.section === 'sprints' ? 'sprints' : 'epics'
)
const listUrl = computed(() =>
  props.section === 'backlog'
    ? `/api/tasks?project_id=${props.project.id}`
    : `${base}/${listKind.value}?`
)
function pageUrl(n: number) {
  return listUrl.value + (listUrl.value.endsWith('?') ? '' : '&') + `limit=100&offset=${n}`
}
const { data, loading, error, reload } = useResource<State>(
  () => String(all.value),
  async (signal) => {
    if (props.section === 'overview') {
      const [stats, epics] = await Promise.all([
        api<Stats>(base + '/stats', { signal }),
        api<WorkItem[]>(base + '/epics?limit=5', { signal })
      ])
      return { stats, list: epics.slice(0, 5) }
    }
    if (props.section === 'kanban') {
      const [board, cards] = await Promise.all([
        api<Board>(base + '/kanban?include_all=' + all.value, { signal }),
        api<Pick<WorkItem, 'id' | 'due_date' | 'assignee' | 'blocked_by'>[]>(
          base + '/kanban-cards?include_all=' + all.value,
          { signal }
        )
      ])
      const details = new Map(cards.map((c) => [c.id, c]))
      for (const story of Object.values(board.columns).flat()) {
        for (const task of story.tasks ?? []) Object.assign(task, details.get(task.id))
      }
      return { board, list: [] }
    }
    const list = items(await api<WorkItem[] | { items: WorkItem[] }>(pageUrl(0), { signal }))
    extra.value = []
    offset.value = list.length
    lastSize.value = list.length
    return { list }
  }
)
const rows = computed(() => {
  const list = [...(data.value?.list || []), ...extra.value]
  if (props.section === 'backlog' && listScope.value !== 'all')
    return list.filter((t) => (listScope.value === 'backlog' ? !t.sprint_id : !!t.sprint_id))
  return list
})
function changed(ids: number[], patch: Partial<WorkItem> | null) {
  if (data.value) data.value = { ...data.value, list: updateRows(data.value.list, ids, patch) }
  extra.value = updateRows(extra.value, ids, patch)
  if (!patch) offset.value = Math.max(0, offset.value - ids.length)
}
function created(rows: WorkItem[]) {
  extra.value = [...rows, ...extra.value]
  offset.value += rows.length
}
const metrics = computed(() => {
  const s = data.value?.stats
  return [
    { title: '工作项', value: s?.total_tasks ?? s?.total ?? 0 },
    { title: '进行中', value: s?.active_tasks ?? s?.active ?? 0 },
    { title: '已完成', value: s?.done_tasks ?? s?.done ?? 0 },
    { title: '待办', value: s?.backlog_tasks ?? s?.backlog ?? 0 }
  ]
})
const rate = computed(() =>
  metrics.value[0].value ? Math.round((100 * metrics.value[2].value) / metrics.value[0].value) : 0
)
const phases = computed(() =>
  Object.entries(data.value?.board?.columns || {})
    .filter(([, stories]) => stories.length)
    .map(([state]) => state)
)
const columns = computed(() => {
  const q = query.value.trim().toLowerCase()
  const stateMap = data.value?.board?.columns || {}
  if (!Object.values(stateMap).some((list) => list.length)) return []
  const order = [
    ...new Set([
      'backlog',
      'confirmed',
      'todo',
      'in_progress',
      'in_review',
      'verifying',
      'done',
      'blocked',
      ...Object.keys(stateMap)
    ])
  ]
  return order
    .filter((state) =>
      phase.value
        ? state === phase.value
        : state in stateMap || ['in_progress', 'in_review', 'done'].includes(state)
    )
    .map((state): [string, WorkItem[]] => [
      state,
      (stateMap[state] || []).filter(
        (s) =>
          !q ||
          [s.title, '#' + s.id, ...(s.tasks || []).map((t) => t.title + ' #' + t.id)].some((v) =>
            v.toLowerCase().includes(q)
          )
      )
    ])
    .filter(([, list]) => !q || list.length)
})
const pagination = new AbortController()
onScopeDispose(() => pagination.abort())
async function more(allPages = false) {
  if (pending.value) return
  pending.value = true
  failure.value = ''
  try {
    do {
      const result = items(
        await api<WorkItem[] | { items: WorkItem[] }>(pageUrl(offset.value), {
          signal: pagination.signal
        })
      )
      const known = new Set([...(data.value?.list || []), ...extra.value].map((i) => i.id))
      const fresh = result.filter((i) => !known.has(i.id))
      extra.value.push(...fresh)
      offset.value += result.length
      lastSize.value = fresh.length ? result.length : 0
    } while (allPages && lastSize.value >= 100 && !pagination.signal.aborted)
  } catch (e) {
    if (!pagination.signal.aborted) failure.value = displayError(e)
  } finally {
    pending.value = false
  }
}
async function toggle(item: WorkItem) {
  if (pending.value) return
  pending.value = true
  failure.value = ''
  try {
    await write('/api/stories/' + item.id, 'PATCH', { in_kanban: !item.in_kanban })
    await reload()
  } catch (e) {
    failure.value = displayError(e)
  } finally {
    pending.value = false
  }
}
function saved(item: WorkItem) {
  const kind = editor.value!
  editor.value = undefined
  void router.push(entityLink(props.project.id, kind, item.id))
}
</script>
<template>
  <section class="wcontent">
    <header class="head">
      <h2>{{ title }}</h2>
      <button
        v-if="section === 'epics' || section === 'overview'"
        class="primary"
        @click="editor = 'epics'"
      >
        <Plus :size="16" />
        新建 Epic
      </button>
      <button v-if="section === 'backlog'" class="primary" @click="editor = 'tasks'">
        <Plus :size="16" />
        新建任务
      </button>
      <button v-if="section === 'sprints'" class="primary" @click="editor = 'sprints'">
        <Plus :size="16" />
        新建迭代
      </button>
      <label v-if="section === 'kanban'" class="checkbox">
        <input v-model="all" type="checkbox" />
        包含未加入看板的 Story
      </label>
    </header>
    <div v-if="error" role="alert" class="error">
      {{ error }}
      <button @click="reload">重试</button>
    </div>
    <p v-if="failure" class="error" role="alert">{{ failure }}</p>
    <p v-if="loading" role="status" class="empty">正在加载…</p>
    <template v-else-if="data && !error">
      <template v-if="section === 'overview'">
        <div class="metrics">
          <div v-for="(metric, index) in metrics" :key="metric.title" class="metric">
            <span>{{ metric.title }}</span>
            <component
              :is="icons[index]"
              :class="'metric-icon mi-' + index"
              :size="33"
              aria-hidden="true"
            />
            <strong>{{ metric.value }}</strong>
          </div>
        </div>
        <div class="completion">
          <div class="head">
            <span>项目完成率</span>
            <strong>{{ rate }}%</strong>
          </div>
          <progress max="100" :value="rate" :aria-label="`项目完成率 ${rate}%`" />
        </div>
        <div class="head">
          <h3>项目 Epics</h3>
          <RouterLink :to="`/project/${project.id}/epics`">查看全部 →</RouterLink>
        </div>
        <WorkList
          :rows="rows"
          :project="project.id"
          kind="epics"
          empty="还没有 Epic，可在上方创建。"
        />
      </template>
      <template v-else-if="section === 'kanban'">
        <div v-if="phases.length" class="tools">
          <label class="searchfield">
            <Search :size="15" />
            <input
              ref="kanbanSearch"
              type="search"
              v-model="query"
              aria-label="搜索看板"
              placeholder="搜索 Story 或子任务"
            />
          </label>
          <select v-model="phase" aria-label="看板状态">
            <option value="">全部阶段</option>
            <option v-for="s in phases" :key="s" :value="s">{{ label(s) }}</option>
          </select>
        </div>
        <div v-if="columns.length" class="kanban" aria-label="按状态排列的 Story" tabindex="0">
          <section
            v-for="[state, stories] in columns"
            :key="state"
            :class="['lane', 'lane-' + state]"
          >
            <header>
              <span :class="['status', state]">{{ label(state) }}</span>
              <b>{{ stories.length }}</b>
            </header>
            <article v-for="story in stories" :key="story.id">
              <small>STORY #{{ story.id }}</small>
              <RouterLink
                :to="{
                  path: entityLink(project.id, 'stories', story.id),
                  state: { boardReturn: router.currentRoute.value.fullPath }
                }"
              >
                {{ story.title }}
              </RouterLink>
              <details v-if="story.tasks?.length">
                <summary>
                  {{ story.tasks?.filter((t) => t.status === 'done').length }} /
                  {{ story.tasks.length }} 项子任务完成
                </summary>
                <div v-for="task in story.tasks" :key="task.id" class="subtask">
                  <RouterLink
                    :to="{
                      path: entityLink(project.id, 'tasks', task.id),
                      state: { boardReturn: router.currentRoute.value.fullPath }
                    }"
                  >
                    {{ task.title }} · {{ label(task.status) }}
                  </RouterLink>
                  <small
                    >{{ task.assignee || '未指派' }}
                    <span v-if="task.due_date">
                      ·
                      {{
                        task.status !== 'done' && task.due_date.slice(0, 10) < day
                          ? '已逾期'
                          : '截止'
                      }}
                      {{ task.due_date.slice(0, 10) }}</span
                    >
                  </small>
                  <RouterLink
                    v-for="pre in task.blocked_by"
                    :key="pre.task_id"
                    :to="entityLink(project.id, 'tasks', pre.task_id)"
                  >
                    等待 #{{ pre.task_id }} {{ pre.title }} ↗
                  </RouterLink>
                </div>
              </details>
              <button :disabled="pending" @click="toggle(story)">
                {{ story.in_kanban ? '移出看板' : '加入看板' }}
              </button>
            </article>
          </section>
        </div>
        <div v-else class="empty">
          <template v-if="query || phase">
            <p>没有匹配的 Story。</p>
            <button
              @click="
                () => {
                  query = ''
                  phase = ''
                }
              "
            >
              清除筛选
            </button>
          </template>
          <template v-else>
            <p>{{ all ? '当前项目还没有 Story。' : '没有已加入看板的 Story。' }}</p>
            <button v-if="!all" @click="all = true">查看全部 Story</button>
            <RouterLink v-else :to="`/project/${project.id}/epics`">前往 Epics</RouterLink>
          </template>
        </div>
      </template>
      <template v-else>
        <div v-if="section === 'backlog'" class="segmented" aria-label="工作项范围">
          <button
            v-for="(n, k) in { all: '全部任务', backlog: '未编入迭代', scheduled: '已编入迭代' }"
            :key="k"
            :class="{ chosen: listScope === k }"
            :aria-pressed="listScope === k"
            @click="listScope = k"
          >
            {{ n }}
          </button>
        </div>
        <WorkList
          :rows="rows"
          :kind="listKind"
          :project="project.id"
          :more="lastSize >= 100"
          :loading-more="pending"
          :empty="section === 'backlog' ? '此范围内没有工作项。' : '当前列表为空。'"
          @more="more"
          @all="more(true)"
          @changed="changed"
          @created="created"
        />
      </template>
    </template>
    <ItemEditor
      v-if="editor"
      :kind="editor"
      :project="project.id"
      :choose-story="editor === 'tasks'"
      :path="base + '/' + editor"
      @close="editor = undefined"
      @saved="saved"
    />
  </section>
</template>
