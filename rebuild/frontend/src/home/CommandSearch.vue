<script setup lang="ts">
import { computed, nextTick, onMounted, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import { ArrowDownLeft, Search, X } from 'lucide-vue-next'
import { api, profile } from '../api'

type Hit = {
  id: number
  title?: string
  name?: string
  key?: string
  project_id?: number
  status?: string
}
type Scope = { key: string; label: string; url: string; path: (h: Hit) => string }
const scopes: Scope[] = [
  { key: 'tasks', label: '任务', url: '/api/tasks/search', path: (h) => '/task/' + h.id },
  {
    key: 'projects',
    label: '项目',
    url: '/api/projects/center',
    path: (h) => '/project/' + h.id + '/overview'
  },
  { key: 'documents', label: '文档', url: '/api/documents', path: (h) => '/documents/' + h.id },
  { key: 'epics', label: 'Epic', url: '/api/search/epics', path: (h) => '/epic/' + h.id },
  { key: 'stories', label: '故事', url: '/api/search/stories', path: (h) => '/story/' + h.id },
  { key: 'sprints', label: '迭代', url: '/api/search/sprints', path: (h) => '/sprint/' + h.id },
  {
    key: 'proposals',
    label: '提案',
    url: '/api/search/proposals',
    path: (h) => '/proposals/' + h.id
  }
]
const destinations = [
  ['项目中心', '/projects'],
  ['全部 Epic', '/epics'],
  ['全部故事', '/stories'],
  ['全部任务', '/tasks'],
  ['缺陷列表', '/bugs'],
  ['文档中心', '/documents'],
  ['需求提案', '/proposals'],
  ['消息通知', '/notifications']
]
const emit = defineEmits<{ close: [] }>(),
  router = useRouter()
const dialog = ref<HTMLDialogElement>(),
  query = ref(''),
  kind = ref(scopes[0]),
  loading = ref(false)
const failed = ref(''),
  hits = ref<Hit[]>([]),
  retry = ref(0),
  active = ref(0)
const rows = computed(() =>
  query.value.trim()
    ? hits.value.map((h) => ({
        label: h.title || h.name || '#' + h.id,
        hint: kind.value.label + ' #' + h.id,
        path: kind.value.path(h)
      }))
    : [...destinations, ...(profile.value?.is_admin ? [['运行监控', '/operations']] : [])].map(
        ([label, path]) => ({ label, path, hint: '前往' })
      )
)
onMounted(() => dialog.value?.showModal())
watch([query, kind, retry], ([value, scope], _, cleanup) => {
  const q = value.trim(),
    controller = new AbortController()
  hits.value = []
  failed.value = ''
  loading.value = !!q
  active.value = 0
  if (!q) return
  const timer = window.setTimeout(async () => {
    try {
      const params = new URLSearchParams({ q, limit: '20' })
      if (scope.key === 'documents') params.set('summary', 'true')
      if (scope.key === 'projects') params.set('scope', 'all')
      const data = await api<Hit[] | { items: Hit[] }>(scope.url + '?' + params, {
        signal: controller.signal
      })
      if (!controller.signal.aborted) hits.value = Array.isArray(data) ? data : data.items
    } catch (cause) {
      if (!controller.signal.aborted) failed.value = (cause as Error).message
    } finally {
      if (!controller.signal.aborted) loading.value = false
    }
  }, 160)
  cleanup(() => {
    window.clearTimeout(timer)
    controller.abort()
  })
})
function go(index: number) {
  const row = rows.value[index]
  if (!row) return
  emit('close')
  void router.push(row.path)
}
async function move(step: number) {
  if (!rows.value.length) return
  active.value = (active.value + step + rows.value.length) % rows.value.length
  await nextTick()
  document.getElementById('command-' + active.value)?.scrollIntoView({ block: 'nearest' })
}
</script>
<template>
  <dialog
    ref="dialog"
    class="search-box"
    aria-labelledby="search-heading"
    @close="emit('close')"
    @click="$event.target === dialog && emit('close')"
  >
    <div class="section-head">
      <h2 id="search-heading">搜索与跳转</h2>
      <button class="icon" aria-label="关闭搜索" @click="emit('close')"><X :size="18" /></button>
    </div>
    <label class="search-input">
      <Search :size="18" />
      <input
        v-model="query"
        autofocus
        role="combobox"
        aria-autocomplete="list"
        aria-controls="command-results"
        :aria-expanded="!!rows.length"
        :aria-activedescendant="rows.length ? 'command-' + active : undefined"
        aria-label="搜索关键词"
        placeholder="输入标题或关键字…"
        @keydown.down.prevent="move(1)"
        @keydown.up.prevent="move(-1)"
        @keydown.enter.prevent="go(active)"
      />
    </label>
    <div class="filters">
      <button v-for="s in scopes" :key="s.key" :aria-pressed="s.key === kind.key" @click="kind = s">
        {{ s.label }}
      </button>
    </div>
    <p v-if="loading" role="status">搜索中…</p>
    <p v-else-if="failed" class="error" role="alert">
      {{ failed }}
      <button @click="retry++">重试</button>
    </p>
    <p v-else-if="query.trim() && !rows.length" class="muted">
      没有匹配的{{ kind.label }}，可切换搜索范围。
    </p>
    <p v-if="!query.trim()" class="muted">快速跳转</p>
    <ul id="command-results" class="result-list" role="listbox" aria-label="搜索与跳转结果">
      <li v-for="(row, i) in rows" :key="row.path" role="presentation">
        <button
          :id="'command-' + i"
          role="option"
          :aria-selected="active === i"
          @pointermove="active = i"
          @click="go(i)"
        >
          <small>{{ row.hint }}</small>
          {{ row.label }}
          <ArrowDownLeft v-if="active === i" :size="15" />
        </button>
      </li>
    </ul>
  </dialog>
</template>
<style scoped>
.result-list {
  max-height: 42vh;
  overflow: auto;
}
.result-list button {
  align-items: center;
  min-height: 38px;
}
.result-list button[aria-selected='true'] {
  background: var(--accent-soft);
  color: var(--accent);
}
.result-list small {
  white-space: nowrap;
}
.result-list svg {
  margin-left: auto;
  flex-shrink: 0;
}
</style>
