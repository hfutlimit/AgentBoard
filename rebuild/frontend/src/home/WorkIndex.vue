<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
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
}
const props = defineProps<{ kind: Kind; revision: number }>()
const labels = { epics: 'Epic', stories: '故事', tasks: '任务', bugs: '缺陷' }
const filters: Record<string, string> = {
  ...statusNames,
  backlog: '待规划',
  confirmed: '已确认',
  verifying:'验证中',
  in_design:'设计中',
  testing:'测试中'
}
const search = ref(''),
  status = ref(''),
  page = ref(0),
  size = 25
watch(
  () => props.kind,
  () => {
    status.value = ''
    search.value = ''
    page.value = 0
  }
)
watch([search, status], () => (page.value = 0), { flush: 'sync' })
const route = useRoute()
watch(
  () => route.query.status,
  (value) => (status.value = typeof value === 'string' ? value : ''),
  { immediate: true }
)
const url = computed(() => {
  const q = new URLSearchParams({
    q: search.value.trim(),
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
const filterOptions = computed(() => {
  const common = ['todo','in_progress','in_review','blocked','done']
  const active = props.kind === 'stories' || props.kind === 'epics'
    ? ['backlog','confirmed',...common,'verifying']
    : common
  return [...new Set([...active, ...items.value.map(row=>row.status), ...(status.value?[status.value]:[])])]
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
      <select v-model="status" aria-label="筛选工作项状态">
        <option value="">全部状态</option>
        <option v-for="value in filterOptions" :key="value" :value="value">{{ filters[value] || value }}</option>
      </select>
    </div>
    <p v-if="busy" class="muted" role="status">正在读取…</p>
    <p v-else-if="error" class="error" role="alert">
      {{ error }}
      <button @click="retry++">重试</button>
    </p>
    <template v-else>
      <p class="muted" v-if="!items.length">没有符合条件的{{ labels[kind] }}。</p>
      <ul v-else class="index-rows">
        <li v-for="row in items" :key="row.id">
          <RouterLink :to="`/project/${row.project_id}/${group}/${row.id}`">
            <span class="item-id">#{{ row.id }}</span>
            <span class="item-title">
              <strong>{{ row.title }}</strong>
              <small>{{ row.project_name }}</small>
            </span>
            <span class="tag">{{ filters[row.status] || row.status }}</span>
            <ChevronRight :size="16" />
          </RouterLink>
        </li>
      </ul>
      <div v-if="total > size" class="pager">
        <button :disabled="!page" @click="page--">上一页</button>
        <span>{{ page + 1 }} / {{ Math.ceil(total / size) }}</span>
        <button :disabled="(page + 1) * size >= total" @click="page++">下一页</button>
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
