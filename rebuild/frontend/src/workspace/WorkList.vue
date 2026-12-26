<script setup lang="ts">
import { computed, nextTick, onMounted, onUnmounted, ref, watch } from 'vue'
import { RouterLink, useRoute, useRouter } from 'vue-router'
import {
  ArrowDown,
  ArrowUp,
  CheckSquare,
  ChevronRight,
  Columns3,
  List,
  Search,
  SlidersHorizontal
} from 'lucide-vue-next'
import { profile } from '../api'
import {
  entityLink,
  label,
  names,
  priorities,
  projectMembers,
  typeLabels,
  useResource,
  type Kind,
  type WorkItem
} from './board'
import { filteredRows, groupName, normalize, sortLabels, type Filters } from './listFilters'
import ListOptions from './ListOptions.vue'
import BulkEditor from './BulkEditor.vue'
import TaskKanban from './TaskKanban.vue'
const props = defineProps<{
  rows: WorkItem[]
  project: number
  kind: Kind
  empty: string
  more?: boolean
  loadingMore?: boolean
}>()
const emit = defineEmits<{
  more: []
  all: []
  changed: [ids: number[], patch: Partial<WorkItem> | null]
  created: [rows: WorkItem[]]
}>()
const route = useRoute(),
  router = useRouter(),
  search = ref<HTMLInputElement>(),
  shell = ref<HTMLElement>()
const storedKey =
  'ab:filters:' +
  profile.value?.id +
  ':' +
  props.project +
  ':' +
  props.kind +
  ':' +
  (route.params.entityId || (route.params.section ? '' : route.params.id) || route.path)
function stored(key: string, local = false): unknown {
  try {
    return JSON.parse((local ? localStorage : sessionStorage).getItem(key) || 'null')
  } catch {
    return null
  }
}
function shared(value: unknown): Filters | undefined {
  if (typeof value !== 'string' || value.length > 6000) return
  try {
    return normalize(JSON.parse(value))
  } catch {
    return
  }
}
const saved = stored(storedKey) as { view?: Filters; page?: number; kanban?: boolean } | null
const kanban = ref(props.kind === 'tasks' && !!saved?.kanban)
const mobileFilters = ref(false)
const presets =
  stored('ab:presets:' + profile.value?.id + ':' + props.project, true) ??
  stored('agentboard_filter_presets', true)
const defaultPreset =
  props.kind === 'tasks' && Array.isArray(presets) ? presets.find((p) => p?.isDefault) : null
const view = ref(shared(route.query.view) || normalize(saved?.view || defaultPreset)),
  page = ref(saved?.page || 1)
const selecting = ref(false),
  selected = ref<number[]>([]),
  lastId = ref<number>(),
  cursor = ref(0),
  help = ref(false)
const { data: roster } = useResource(
  () => String(props.project),
  async (signal) => (props.kind === 'tasks' ? projectMembers(props.project, signal) : [])
)
const memberNames = computed(() =>
  Object.fromEntries(
    (roster.value || []).map((m) => [m.user_id, m.username || '用户 #' + m.user_id])
  )
)
const filtered = computed(() =>
  filteredRows(props.rows, view.value, profile.value?.id, memberNames.value)
)
const pages = computed(() => Math.max(1, Math.ceil(filtered.value.length / 20)))
const visible = computed(() => filtered.value.slice((page.value - 1) * 20, page.value * 20))
const groups = computed(() => {
  const result = new Map<string, WorkItem[]>()
  for (const t of visible.value) {
    const name = groupName(t, view.value.groupBy, memberNames.value)
    if (!result.has(name)) result.set(name, [])
    result.get(name)!.push(t)
  }
  return [...result.entries()]
})
const orderIds = computed(() => groups.value.flatMap(([, rows]) => rows.map((t) => t.id)))
const selectedRows = computed(() => props.rows.filter((r) => selected.value.includes(r.id)))
const allSelected = computed(
  () => !!visible.value.length && visible.value.every((t) => selected.value.includes(t.id))
)
const states = computed(() => [
  ...new Set([...props.rows.map((r) => r.status), ...view.value.statuses])
])
const refined = computed(() => JSON.stringify(view.value) !== JSON.stringify(normalize({})))
const availableSort = computed(() =>
  props.kind === 'tasks' ? sortLabels : { created_at: '创建时间', title: '标题', status: '状态' }
)
function clear() {
  view.value = normalize({})
  page.value = 1
}
watch(
  view,
  () => {
    page.value = 1
    cursor.value = 0
    selected.value = []
  },
  { deep: true }
)
watch(
  () => route.query.view,
  (value) => {
    if (shared(value)) view.value = shared(value)!
  }
)
watch(
  [view, page, kanban],
  () => {
    try {
      sessionStorage.setItem(
        storedKey,
        JSON.stringify({ view: view.value, page: page.value, kanban: kanban.value })
      )
    } catch {
      /* Storage is optional. */
    }
  },
  { deep: true }
)
watch(
  pages,
  (count) => {
    page.value = Math.min(count, page.value)
  },
  { immediate: true }
)
watch(
  () => props.rows,
  (rows) => {
    const present = new Set(rows.map((t) => t.id))
    selected.value = selected.value.filter((id) => present.has(id))
  }
)
function detail(id: number) {
  return {
    path: entityLink(props.project, props.kind, id),
    state: {
      boardReturn: route.fullPath,
      boardItems: orderIds.value,
      contextProject: props.project
    }
  }
}
function pick(id: number, range = false) {
  const checked = new Set(selected.value),
    ids = orderIds.value,
    anchor = ids.indexOf(lastId.value || 0),
    current = ids.indexOf(id)
  const next =
    range && anchor >= 0
      ? ids.slice(Math.min(anchor, current), Math.max(anchor, current) + 1)
      : [id]
  const add = !checked.has(id)
  for (const n of next) {
    if (add && checked.size < 100) checked.add(n)
    else if (!add) checked.delete(n)
  }
  selected.value = [...checked]
  lastId.value = id
}
function selectPage() {
  selecting.value = true
  const checked = new Set(selected.value)
  const remove = allSelected.value
  for (const n of orderIds.value) {
    if (remove) checked.delete(n)
    else if (checked.size < 100) checked.add(n)
  }
  selected.value = [...checked]
}
function cancel() {
  selected.value = []
  selecting.value = false
}
function switchView() {
  kanban.value = !kanban.value
  cancel()
}
function apply(ids: number[], patch: Partial<WorkItem> | null) {
  selected.value = selected.value.filter((id) => !ids.includes(id))
  emit('changed', ids, patch)
}
function first(field: 'statuses' | 'types' | 'priorities', evt: Event) {
  const value = (evt.target as HTMLSelectElement).value
  view.value[field] = value ? [value] : []
}
function keys(e: KeyboardEvent) {
  if (
    e.defaultPrevented ||
    e.altKey ||
    (e.metaKey && e.key !== 'a') ||
    (e.ctrlKey && e.key !== 'a') ||
    document.querySelector('dialog[open]')
  )
    return
  const target = e.target as HTMLElement | null
  if (target?.closest('input,textarea,select,[contenteditable=true],[role=dialog]')) return
  if (e.key === '/' || e.key === 's') {
    if (search.value) {
      e.preventDefault()
      search.value.focus()
    }
    return
  }
  if (target !== document.body && !shell.value?.contains(target)) return
  if (e.key === 'v' && props.kind === 'tasks') {
    e.preventDefault()
    kanban.value = !kanban.value
    cancel()
    return
  }
  if (e.key === 'e') {
    const id = Number(target?.closest('[data-row-id]')?.getAttribute('data-row-id'))
    if (id) {
      e.preventDefault()
      const row = detail(id)
      void router.push({ ...row, state: { ...row.state, editWorkItem: true } })
    }
    return
  }
  if (e.key === '?') {
    e.preventDefault()
    help.value = !help.value
    return
  }
  if (e.key === 'Escape') {
    cancel()
    help.value = false
    return
  }
  if ((e.ctrlKey || e.metaKey) && e.key === 'a' && props.kind === 'tasks') {
    e.preventDefault()
    selectPage()
    return
  }
  if (!['j', 'k'].includes(e.key) || !orderIds.value.length) return
  const active = orderIds.value.indexOf(
    Number(target?.closest('[data-row-id]')?.getAttribute('data-row-id'))
  )
  cursor.value =
    active < 0
      ? e.key === 'j'
        ? 0
        : orderIds.value.length - 1
      : Math.max(0, Math.min(orderIds.value.length - 1, active + (e.key === 'j' ? 1 : -1)))
  e.preventDefault()
  void nextTick(() =>
    shell.value
      ?.querySelector<HTMLElement>('[data-row-id="' + orderIds.value[cursor.value] + '"] .wrow')
      ?.focus()
  )
}
onMounted(() => window.addEventListener('keydown', keys))
onUnmounted(() => window.removeEventListener('keydown', keys))
</script>
<template>
  <div ref="shell" class="wlist">
    <div v-if="rows.length || refined || more" class="filter-area" :class="{ expanded: mobileFilters }">
      <div class="tools">
        <label class="searchfield">
          <Search :size="15" aria-hidden="true" />
          <input
            ref="search"
            v-model="view.search"
            type="search"
            :aria-label="'搜索' + names[kind]"
            placeholder="搜索标题、编号或内容"
          />
          <kbd>/</kbd>
        </label>
        <button class="mobile-control" :aria-expanded="mobileFilters" @click="mobileFilters = !mobileFilters">
          <SlidersHorizontal :size="14" />{{ mobileFilters ? '收起筛选' : '筛选排序' }}
        </button>
        <button v-if="kind === 'tasks'" class="mobile-control" :aria-label="kanban ? '切换列表' : '切换看板'" @click="switchView">
          <component :is="kanban ? List : Columns3" :size="14" />{{ kanban ? '列表' : '看板' }}
        </button>
        <select
          :value="view.statuses.length === 1 ? view.statuses[0] : ''"
          aria-label="筛选状态"
          @change="first('statuses', $event)"
        >
          <option value="">{{ view.statuses.length > 1 ? '多项状态' : '全部状态' }}</option>
          <option v-for="s in states" :key="s" :value="s">{{ label(s) }}</option>
        </select>
        <select
          v-if="kind === 'tasks'"
          :value="view.types.length === 1 ? view.types[0] : ''"
          aria-label="筛选类型"
          @change="first('types', $event)"
        >
          <option value="">{{ view.types.length > 1 ? '多项类型' : '全部类型' }}</option>
          <option v-for="(v, k) in typeLabels" :key="k" :value="k">{{ v }}</option>
        </select>
        <select
          v-if="kind === 'tasks'"
          :value="view.priorities.length === 1 ? view.priorities[0] : ''"
          aria-label="筛选优先级"
          @change="first('priorities', $event)"
        >
          <option value="">{{ view.priorities.length > 1 ? '多项优先级' : '全部优先级' }}</option>
          <option v-for="(v, k) in priorities" :key="k" :value="k">{{ v }}</option>
        </select>
      </div>
      <div class="list-controls">
        <label class="sortfield">
          排序
          <select v-model="view.sortKey" aria-label="排序方式">
            <option v-for="(v, k) in availableSort" :key="k" :value="k">{{ v }}</option>
          </select>
        </label>
        <button
          :aria-label="view.sortOrder === 'desc' ? '降序，切换升序' : '升序，切换降序'"
          @click="view.sortOrder = view.sortOrder === 'desc' ? 'asc' : 'desc'"
        >
          <component :is="view.sortOrder === 'desc' ? ArrowDown : ArrowUp" :size="14" />
        </button>
        <button
          v-if="kind === 'tasks'"
          class="desktop-view"
          :aria-pressed="kanban"
          @click="switchView"
        >
          <component :is="kanban ? List : Columns3" :size="14" />
          {{ kanban ? '切换列表' : '切换看板' }}
        </button>
        <button
          v-if="kind === 'tasks' && !kanban"
          :aria-pressed="selecting"
          @click="selecting ? cancel() : (selecting = true)"
        >
          <CheckSquare :size="14" />
          批量选择
        </button>
        <button aria-label="列表快捷键" @click="help = !help">?</button>
        <ListOptions
          v-if="kind === 'tasks'"
          v-model="view"
          :rows="rows"
          :filtered="filtered"
          :members="memberNames"
          :project="project"
        />
      </div>
      <p v-if="help" class="hint">
        / 搜索 · J / K 浏览 · Enter 打开 · E 编辑 · N 新建 · V 切换看板 · Ctrl / ⌘ A 选择本页 ·
        Shift + 点击连续选择 · Esc 取消选择
      </p>
      <div class="filter-result">
        <span aria-live="polite">
          {{ more ? '已载入项中' : '' }}{{ filtered.length }} 项{{ refined ? '匹配' : '' }}
        </span>
        <button v-if="refined" class="link-button" @click="clear">清除筛选</button>
        <button v-if="more" :disabled="loadingMore" class="link-button" @click="emit('all')">
          {{ loadingMore ? '正在加载…' : '载入全部工作项' }}
        </button>
      </div>
    </div>
    <BulkEditor
      v-if="kind === 'tasks' && !kanban"
      :selected="selectedRows"
      :project="project"
      :members="memberNames"
      @applied="apply"
      @created="(rows) => emit('created', rows)"
      @clear="cancel"
    />
    <label v-if="selecting && visible.length" class="checkbox all-page">
      <input type="checkbox" :checked="allSelected" @change="selectPage" />
      选择本页 {{ visible.length }} 项
    </label>
    <TaskKanban :members="memberNames" v-if="kanban" :rows="filtered" :project="project" @changed="apply" />
    <div v-else-if="visible.length" class="work-rows">
      <section v-for="[group, groupRows] in groups" :key="group">
        <h4 v-if="group">
          {{ group }}
          <small>{{ groupRows.length }}</small>
        </h4>
        <div
          v-for="row in groupRows"
          :key="row.id"
          :data-row-id="row.id"
          :class="['row-wrap', { picked: selected.includes(row.id) }]"
        >
          <input
            v-if="selecting"
            type="checkbox"
            :aria-label="'选择 ' + row.title"
            :checked="selected.includes(row.id)"
            :disabled="selected.length >= 100 && !selected.includes(row.id)"
            @click="pick(row.id, $event.shiftKey)"
          />
          <RouterLink
            class="wrow"
            :to="detail(row.id)"
            @click.capture="
              (e: MouseEvent) => {
                if (selecting && (e.ctrlKey || e.shiftKey)) {
                  e.preventDefault()
                  e.stopImmediatePropagation()
                  pick(row.id, e.shiftKey)
                }
              }
            "
          >
            <span class="wid">#{{ row.id }}</span>
            <span class="wtitle">
              {{ row.title }}
              <small v-if="row.type">
                {{ typeLabels[row.type] || row.type }} ·
                {{ priorities[row.priority || 'medium'] }}优先级
                <span v-if="row.assignee_id">
                  · {{ memberNames[String(row.assignee_id)] || '用户 #' + row.assignee_id }}
                </span>
                <span v-if="row.due_date">· {{ row.due_date.slice(0, 10) }} 截止</span>
              </small>
            </span>
            <span :class="['status', row.status]">{{ label(row.status) }}</span>
            <ChevronRight aria-hidden="true" :size="15" />
          </RouterLink>
          <div v-if="row.blocked_by?.length" class="waiting-links">
            <RouterLink v-for="pre in row.blocked_by" :key="pre.task_id"
              :to="detail(pre.task_id)">等待 #{{ pre.task_id }} {{ pre.title }} ↗</RouterLink>
          </div>
        </div>
      </section>
    </div>
    <p v-else class="empty">{{ rows.length ? '当前筛选没有匹配项。' : empty }}</p>
    <div v-if="(!kanban && pages > 1) || more" class="pager">
      <button v-if="!kanban && pages > 1" :disabled="page === 1" @click="page--">上一页</button>
      <span v-if="!kanban && pages > 1">{{ page }} / {{ pages }}</span>
      <button v-if="!kanban && page < pages" @click="page++">下一页</button>
      <button
        v-if="more && (kanban || page === pages)"
        :disabled="loadingMore"
        @click="$emit('more')"
      >
        加载更多
      </button>
    </div>
  </div>
</template>
<style scoped>
.list-controls,
.list-controls button {
  display: flex;
  align-items: center;
  gap: 0.4rem;
}
.list-controls {
  flex-wrap: wrap;
  margin: 0.4rem 0;
}
.list-controls :deep(.options) {
  width: 100%;
}
.list-controls > button,
.list-controls > label,
.sortfield select {
  font-size: 0.8rem;
}
.sortfield select {
  padding: 0.32rem;
}
.searchfield kbd {
  margin-right: 0.5rem;
}
.row-wrap {
  display: flex;
  align-items: center;
  gap: 0.45rem;
  border-bottom: 1px solid var(--border);
}
.row-wrap .wrow {
  flex: 1;
  min-width: 0;
  border: 0;
}
.row-wrap.picked {
  background: var(--accent-soft);
}
.all-page,
.hint,
.filter-result {
  font-size: 0.8rem;
  margin: 0.5rem 0;
}
.hint,
h4 small {
  color: var(--muted);
}
.filter-area .mobile-control {
  display: none;
}
@media (max-width: 760px) {
  .filter-area .tools .searchfield {
    flex: 1 1 100%;
  }
  .filter-area .mobile-control {
    display: inline-flex;
    align-items: center;
    gap: .35rem;
    font-size: .8rem;
  }
  .filter-area .desktop-view,
  .filter-area:not(.expanded) > .tools > select,
  .filter-area:not(.expanded) > .list-controls,
  .filter-area:not(.expanded) > .hint {
    display: none;
  }
}
.work-rows h4 {
  margin: 1rem 0 0.25rem;
  font-size: 0.9rem;
}
</style>
