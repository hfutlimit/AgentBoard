<script setup lang="ts">
import { computed, ref } from 'vue'
import { Bookmark, SlidersHorizontal, Download, Link } from 'lucide-vue-next'
import { useRoute, useRouter } from 'vue-router'
import { profile } from '../api'
import { label, priorities, typeLabels, type WorkItem } from './board'
import { normalize, dueLabels, groupLabels, tags, type Filters, type Preset } from './listFilters'
const props = defineProps<{
  rows: WorkItem[]
  filtered: WorkItem[]
  members: Record<string, string>
  project: number
}>()
const view = defineModel<Filters>({ required: true })
const route = useRoute(),
  router = useRouter()
const open = ref(false),
  name = ref(''),
  message = ref(''),
  url = ref('')
const storageKey = 'ab:presets:' + profile.value?.id + ':' + props.project
function read(): Preset[] {
  try {
    const raw = JSON.parse(
      localStorage.getItem(storageKey) ?? localStorage.getItem('agentboard_filter_presets') ?? '[]'
    )
    if (!Array.isArray(raw)) return []
    return raw
      .filter((p) => typeof p?.name === 'string')
      .map((p, i) => ({
        ...normalize(p),
        name: p.name,
        id: String(p.id || i),
        isDefault: !!p.isDefault
      }))
  } catch {
    return []
  }
}
const presets = ref(read())
function persist() {
  try {
    localStorage.setItem(storageKey, JSON.stringify(presets.value))
  } catch {
    message.value = '当前浏览器不允许存储预设。'
  }
}
function save() {
  const title = name.value.trim()
  if (!title) return
  const old = presets.value.find((p) => p.name === title)
  const item = {
    ...normalize(view.value),
    name: title,
    id: old?.id || crypto.randomUUID(),
    isDefault: old?.isDefault || false
  }
  presets.value = [...presets.value.filter((p) => p.id !== item.id), item]
  name.value = ''
  message.value = '已保存“' + title + '”'
  persist()
}
function remove(id: string) {
  presets.value = presets.value.filter((p) => p.id !== id)
  persist()
}
function preferred(p: Preset) {
  presets.value = presets.value.map((row) => ({
    ...row,
    isDefault: row.id === p.id ? !p.isDefault : false
  }))
  persist()
}
function apply(p: Preset) {
  view.value = normalize(p)
  message.value = '已应用“' + p.name + '”'
}
function toggle(field: 'types' | 'priorities' | 'assignees' | 'statuses', key: string) {
  const set = new Set(view.value[field])
  if (set.has(key)) set.delete(key)
  else set.add(key)
  view.value = { ...view.value, [field]: [...set] }
}
const allTags = computed(() => [...new Set(props.rows.flatMap(tags))].sort())
const people = computed(() =>
  Object.fromEntries([['unassigned', '未指派'], ...Object.entries(props.members)])
)
const dimensions = computed(() => [
  {
    name: '状态',
    key: 'statuses' as const,
    options: Object.fromEntries(
      [...new Set(props.rows.map((t) => t.status))].map((s) => [s, label(s)])
    )
  },
  { name: '类型', key: 'types' as const, options: typeLabels },
  { name: '优先级', key: 'priorities' as const, options: priorities },
  { name: '指派人', key: 'assignees' as const, options: people.value }
])
async function share() {
  const target = router.resolve({
    path: route.path,
    query: { ...route.query, view: JSON.stringify(view.value) }
  })
  url.value = new URL(target.href, location.origin).href
  try {
    await navigator.clipboard.writeText(url.value)
    message.value = '视图链接已复制'
    url.value = ''
  } catch {
    message.value = '请复制下方链接'
  }
}
function csv() {
  const cell = (x: unknown) => {
    let s = String(x ?? '')
    if (/^[=+@\-\t\r]/.test(s)) s = "'" + s
    return '"' + s.replaceAll('"', '""') + '"'
  }
  const rows = [
    ['编号', '标题', '类型', '状态', '优先级', '指派人', '截止日期'],
    ...props.filtered.map((t) => [
      t.id,
      t.title,
      typeLabels[t.type || ''],
      label(t.status),
      priorities[t.priority || ''],
      t.assignee_id ? props.members[String(t.assignee_id)] || t.assignee_id : '未指派',
      t.due_date?.slice(0, 10)
    ])
  ]
  const href = URL.createObjectURL(
    new Blob(['\uFEFF' + rows.map((r) => r.map(cell).join(',')).join('\r\n')], {
      type: 'text/csv;charset=utf-8'
    })
  )
  const a = document.createElement('a')
  a.href = href
  a.download = 'AgentBoard-工作项.csv'
  a.click()
  setTimeout(() => URL.revokeObjectURL(href), 1000)
}
</script>
<template>
  <button class="options-toggle" :aria-expanded="open" @click="open = !open">
    <SlidersHorizontal :size="14" />
    视图选项
    <span v-if="presets.length">{{ presets.length }}</span>
  </button>
  <section v-if="open" class="options" aria-label="视图选项">
    <div class="filters">
      <fieldset v-for="d in dimensions" :key="d.key">
        <legend>{{ d.name }}</legend>
        <div class="chips">
          <button
            v-for="(name, key) in d.options"
            :key="key"
            :aria-pressed="view[d.key].includes(key)"
            @click="toggle(d.key, key)"
          >
            {{ name }}
          </button>
        </div>
      </fieldset>
    </div>
    <div class="tools">
      <label>
        截止日期
        <select v-model="view.due">
          <option value="">全部日期</option>
          <option v-for="(n, k) in dueLabels" :key="k" :value="k">{{ n }}</option>
        </select>
      </label>
      <label v-if="allTags.length">
        标签
        <select v-model="view.tag">
          <option value="">全部标签</option>
          <option v-for="t in allTags" :key="t">{{ t }}</option>
        </select>
      </label>
      <label>
        分组方式
        <select v-model="view.groupBy">
          <option v-for="(n, k) in groupLabels" :key="k" :value="k">{{ n }}</option>
        </select>
      </label>
      <label class="checkbox">
        <input type="checkbox" v-model="view.mineOnly" />
        只看指派给我的任务
      </label>
    </div>
    <div class="saved">
      <h3>
        <Bookmark :size="15" />
        筛选预设
      </h3>
      <form @submit.prevent="save">
        <label class="name">
          <input
            v-model="name"
            aria-label="预设名称"
            maxlength="60"
            placeholder="输入预设名称"
            required
          />
        </label>
        <button :disabled="!name.trim()">保存预设</button>
      </form>
      <div v-for="p in presets" :key="p.id" class="preset">
        <button @click="apply(p)">{{ p.name }}</button>
        <button
          :aria-label="(p.isDefault ? '取消默认 ' : '设为默认 ') + p.name"
          @click="preferred(p)"
        >
          {{ p.isDefault ? '默认预设' : '设为默认' }}
        </button>
        <button :aria-label="'删除预设 ' + p.name" @click="remove(p.id)">删除</button>
      </div>
    </div>
    <div class="tools">
      <button @click="share">
        <Link :size="14" />
        复制视图链接
      </button>
      <button @click="csv" :disabled="!filtered.length">
        <Download :size="14" />
        导出筛选结果
      </button>
    </div>
    <input
      v-if="url"
      readonly
      :value="url"
      aria-label="视图链接"
      @focus="($event.target as HTMLInputElement).select()"
    />
    <span v-if="message" role="status">{{ message }}</span>
  </section>
</template>
<style scoped>
.options-toggle,
.options button,
.saved h3,
.saved form,
.preset,
.chips {
  display: inline-flex;
  align-items: center;
  gap: 0.4rem;
}
.options {
  display: grid;
  gap: 0.9rem;
  margin: 0.5rem 0;
  padding: 1rem;
  border: 1px solid var(--border);
  border-radius: 0.65rem;
  background: var(--surface);
}
.filters,
.saved {
  display: grid;
  gap: 0.5rem;
}
.filters fieldset {
  display: flex;
  align-items: baseline;
  min-width: 0;
  padding: 0;
  border: 0;
}
.filters legend {
  font-size: 0.8rem;
  color: var(--muted);
  margin-bottom: 0.2rem;
}
.chips,
.preset,
.saved form {
  flex-wrap: wrap;
}
.chips button {
  font-size: 0.78rem;
  padding: 0.25rem 0.55rem;
  border-radius: 1rem;
}
.chips [aria-pressed='true'] {
  background: var(--accent-soft);
  color: var(--accent);
  border-color: var(--accent);
}
.options .tools {
  flex-wrap: wrap;
}
.options .tools label {
  font-size: 0.85rem;
}
.saved .name {
  max-width: 100%;
}
.preset > button:first-child {
  font-weight: 650;
}
.preset > button + button {
  font-size: 0.75rem;
  color: var(--muted);
}
</style>
