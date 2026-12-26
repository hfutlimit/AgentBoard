<script setup lang="ts">
import { nextTick, computed, ref, watch } from 'vue'
import { queues, todayQueues, useToday } from './queues'
import { useRoute, useRouter } from 'vue-router'
import { ChevronRight, Search } from 'lucide-vue-next'
import { statusNames } from './types'
import { usePage } from '../shared/usePage'

type Kind = 'epics' | 'stories' | 'tasks' | 'bugs'
interface Item {
  id: number
  title: string
  status: string
  project_id: number
  project_name: string
  changed_at: string
  due_date?: string
  blocked_by?: { task_id: number; title: string }[]
}
const props = defineProps<{ kind: Kind; revision: number }>()
const labels = { epics: 'Epic', stories: '故事', tasks: '任务', bugs: '缺陷' }
const filters: Record<string, string> = {
  ...statusNames,
  backlog: '待规划',
  confirmed: '已确认',
  verifying: '验证中',
  in_design: '设计中',
  testing: '测试中'
}
const route = useRoute(),
  router = useRouter(),
  day = useToday()
const size = 25
const page = computed(() =>
  Math.max(0, Math.min(80000000, parseInt(String(route.query.page), 10) - 1 || 0))
)
function update(fields: Record<string, string | undefined>) {
  void router.replace({ query: { ...route.query, page: undefined, ...fields } })
}
function field(name: string) {
  return computed({
    get: () => (typeof route.query[name] === 'string' ? (route.query[name] as string) : ''),
    set: (value: string) => update({ [name]: value || undefined })
  })
}
const search = field('q'),
  status = field('status'),
  queue = field('queue')
const choices = [...queues, ...todayQueues]
const activeQueue = computed(() =>
  ['tasks', 'bugs'].includes(props.kind) && choices.some((t) => t.id === queue.value)
    ? queue.value
    : ''
)
function goto(n: number) {
  update({ page: n > 0 ? String(n + 1) : undefined })
}
const url = computed(() => {
  const q = new URLSearchParams({
    q: search.value.trim(),
    ...(activeQueue.value ? { queue: activeQueue.value, day: day.value } : {}),
    status: status.value,
    offset: String(page.value * size),
    limit: String(size)
  })
  return '/api/work-items/' + props.kind + '?' + q
})
const retry = ref(0)
const { items, total, busy, error } = usePage<Item>(
  url,
  computed(() => retry.value + props.revision)
)
const indexList = ref<HTMLUListElement>()
function remember(id: number, index: number) {
  const indexReturn = { id, index, top: window.scrollY, path: route.fullPath }
  history.replaceState({ ...history.state, indexReturn }, '')
  void router.push({
    path: '/project/' + items.value[index].project_id + '/' + group.value + '/' + id,
    state: { boardReturn: route.fullPath, indexReturn }
  })
}
// Returning to an asynchronous list needs a second scroll after its rows exist.
let restore = history.state?.indexReturn
watch(busy, async (loading) => {
  if (loading || error.value) return
  if (page.value && page.value * size >= total.value) {
    goto(Math.max(0, Math.ceil(total.value / size) - 1))
    return
  }
  if (!restore || restore.path !== route.fullPath) return
  await nextTick()
  const links = indexList.value?.querySelectorAll('a')
  if (links?.length) {
    const target =
      Array.from(links).find((a) => a.dataset.id === String(restore.id)) ||
      links[Math.min(links.length - 1, restore.index)]
    window.scrollTo(0, restore.top)
    target?.focus({ preventScroll: true })
    target?.scrollIntoView({ block: 'nearest' })
  }
  restore = undefined
})
const filterOptions = computed(() => {
  const common = ['todo', 'in_progress', 'in_review', 'blocked', 'done']
  const active =
    props.kind === 'stories' || props.kind === 'epics'
      ? ['backlog', 'confirmed', ...common, 'verifying']
      : common
  return [
    ...new Set([
      ...active,
      ...items.value.map((row) => row.status),
      ...(status.value ? [status.value] : [])
    ])
  ]
})
const group = computed(() => (props.kind === 'bugs' ? 'tasks' : props.kind))
</script>
<template>
  <section class="panel work-index">
    <div class="work-index-filters">
      <label>
        <Search :size="16" />
        <input
          v-model="search"
          type="search"
          :placeholder="'搜索' + labels[kind] + '标题或项目'"
          aria-label="搜索标题或项目"
        />
      </label>
      <select v-if="kind === 'tasks' || kind === 'bugs'" v-model="queue" aria-label="工作队列">
        <option value="">全部任务范围</option>
        <option v-for="t in choices" :key="t.id" :value="t.id">{{ t.name }}</option>
      </select>
      <select v-model="status" aria-label="筛选工作项状态">
        <option value="">全部状态</option>
        <option v-for="value in filterOptions" :key="value" :value="value">
          {{ filters[value] || value }}
        </option>
      </select>
    </div>
    <p v-if="busy" class="muted" role="status">正在读取…</p>
    <p v-else-if="error" class="error" role="alert">
      {{ error }}
      <button @click="retry++">重试</button>
    </p>
    <template v-else>
      <small class="muted">共 {{ total }} 项</small>
      <p class="muted" v-if="!items.length">没有符合条件的{{ labels[kind] }}。</p>
      <ul v-else ref="indexList" class="index-rows">
        <li v-for="(row, i) in items" :key="row.id">
          <RouterLink
            :to="{
              path: `/project/${row.project_id}/${group}/${row.id}`,
              state: { boardReturn: route.fullPath }
            }"
            :data-id="row.id"
            @click.capture.exact.prevent="remember(row.id, i)"
          >
            <span class="item-id">#{{ row.id }}</span>
            <span class="item-title">
              <strong>{{ row.title }}</strong>
              <small
                >{{ row.project_name
                }}{{ row.due_date ? ' · ' + row.due_date.slice(0, 10) + ' 截止' : '' }}</small
              >
              <small v-if="row.blocked_by?.length"
                >等待 #{{ row.blocked_by[0].task_id }} {{ row.blocked_by[0].title }}</small
              >
            </span>
            <span class="tag">{{ filters[row.status] || row.status }}</span>
            <ChevronRight :size="16" />
          </RouterLink>
        </li>
      </ul>
      <div v-if="total > size" class="pager">
        <button :disabled="!page" @click="goto(page - 1)">上一页</button>
        <span>{{ page + 1 }} / {{ Math.ceil(total / size) }}</span>
        <button :disabled="(page + 1) * size >= total" @click="goto(page + 1)">下一页</button>
      </div>
    </template>
  </section>
</template>
<style scoped>
.work-index-filters,
.work-index-filters label,
.index-rows a {
  display: flex;
  align-items: center;
  gap: 0.7rem;
}
.work-index-filters {
  flex-wrap: wrap;
  margin-bottom: 1.15rem;
}
.work-index-filters label {
  flex: 1;
  min-width: 12rem;
}
.work-index-filters input {
  width: 100%;
}
.index-rows {
  margin: 0;
  padding: 0;
  list-style: none;
}
.index-rows a {
  border-top: 1px solid var(--border);
  padding: 0.8rem 0.2rem;
}
.index-rows a:focus {
  outline: 2px solid var(--accent);
  outline-offset: 2px;
}
.item-title {
  min-width: 0;
  flex: 1;
}
.item-title strong,
.item-title small {
  display: block;
  overflow-wrap: anywhere;
}
.item-id {
  color: var(--muted);
  font-variant-numeric: tabular-nums;
  min-width: 3em;
}
</style>
