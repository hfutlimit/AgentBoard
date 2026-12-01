<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { Folder, Search, Star } from 'lucide-vue-next'
import { api } from '../api'
import { usePage } from '../shared/usePage'
import { favoriteProjects, recentProjects, toggleFavorite } from './projectPreferences'
import type { Project } from './types'

const props = defineProps<{ revision: number }>()
const scopes = [
  ['active', '活跃项目'],
  ['favorite', '已收藏'],
  ['recent', '最近访问'],
  ['mine', '我参与的'],
  ['created', '我创建的'],
  ['archived', '已归档'],
  ['all', '全部']
]
const scope = ref('active'),
  sort = ref('recent'),
  search = ref(''),
  page = ref(0)
const size = 12,
  refresh = ref(0),
  selecting = ref(false),
  checked = ref<number[]>([])
const pending = ref(false),
  actionError = ref(''),
  actionMessage = ref(''),
  confirm = ref<HTMLDialogElement>()
const archive = ref(true)
watch(
  [scope, sort, search],
  () => {
    page.value = 0
    checked.value = []
  },
  { flush: 'sync' }
)
watch(page, () => (checked.value = []), { flush: 'sync' })
const url = computed(() => {
  const localIds =
    scope.value === 'favorite'
      ? favoriteProjects.value
      : scope.value === 'recent'
        ? recentProjects.value
        : null
  if (localIds && !localIds.length) return ''
  const params = new URLSearchParams({
    scope: localIds ? 'all' : scope.value,
    sort: sort.value,
    q: search.value.trim(),
    limit: String(size),
    offset: String(page.value * size)
  })
  localIds?.forEach((id) => params.append('ids', String(id)))
  return '/api/projects/center?' + params
})
const { items, total, busy, error } = usePage<Project>(
  url,
  computed(() => refresh.value + props.revision)
)
const visible = computed(() =>
  scope.value === 'recent'
    ? [...items.value].sort(
        (a, b) => recentProjects.value.indexOf(a.id) - recentProjects.value.indexOf(b.id)
      )
    : items.value
)
watch(total, (count) => {
  if (page.value && page.value * size >= count)
    page.value = Math.max(0, Math.ceil(count / size) - 1)
})
const chosen = computed(() =>
  visible.value.filter((row) => row.can_manage && checked.value.includes(row.id))
)
const actionable = computed(() => chosen.value.filter((row) => row.is_archived !== archive.value))
function toggleSelect() {
  selecting.value = !selecting.value
  checked.value = []
  actionError.value = ''
  actionMessage.value = ''
}
function requestArchive(value: boolean) {
  archive.value = value
  actionError.value = ''
  if (actionable.value.length) confirm.value?.showModal()
}
async function apply() {
  if (pending.value || !actionable.value.length) return
  pending.value = true
  actionError.value = ''
  const count = actionable.value.length
  try {
    await api('/api/projects/bulk-' + (archive.value ? 'archive' : 'unarchive'), {
      method: 'POST',
      body: JSON.stringify({ ids: actionable.value.map((row) => row.id) })
    })
    actionMessage.value = (archive.value ? '已归档' : '已恢复') + ' ' + count + ' 个项目'
    confirm.value?.close()
    selecting.value = false
    checked.value = []
    refresh.value++
  } catch (cause) {
    actionError.value = (cause as Error).message
  } finally {
    pending.value = false
  }
}
</script>
<template>
  <section class="panel project-list">
    <div class="section-head">
      <h2>
        项目列表
        <small v-if="!busy && !error">{{ total }}</small>
      </h2>
      <button
        v-if="selecting || visible.some((p) => p.can_manage)"
        class="text-btn"
        @click="toggleSelect"
      >
        {{ selecting ? '退出批量操作' : '批量管理' }}
      </button>
    </div>
    <div class="filters" aria-label="项目范围">
      <button
        v-for="[id, name] in scopes"
        :key="id"
        :aria-pressed="scope === id"
        @click="scope = id"
      >
        {{ name }}
      </button>
    </div>
    <div class="project-tools">
      <label>
        <Search :size="16" />
        <input
          v-model="search"
          type="search"
          aria-label="搜索项目"
          placeholder="搜索名称、代号或描述"
        />
      </label>
      <select v-if="scope !== 'recent'" v-model="sort" aria-label="项目排序">
        <option value="recent">最近活动</option>
        <option value="name">项目名称</option>
        <option value="tasks">任务数量</option>
        <option value="created">创建时间</option>
      </select>
    </div>
    <div v-if="selecting" class="batch-tools">
      <span>已选 {{ chosen.length }} 项</span>
      <button :disabled="busy || !chosen.some((p) => !p.is_archived)" @click="requestArchive(true)">
        归档
      </button>
      <button :disabled="busy || !chosen.some((p) => p.is_archived)" @click="requestArchive(false)">
        恢复
      </button>
    </div>
    <p v-if="actionMessage" class="muted" role="status">{{ actionMessage }}</p>
    <p v-if="busy" role="status" class="empty">正在读取项目…</p>
    <p v-else-if="error" class="error" role="alert">
      {{ error }}
      <button @click="refresh++">重试</button>
    </p>
    <div v-else-if="!visible.length" class="empty">
      <Folder :size="28" />
      <h3>
        {{
          scope === 'favorite' && !search
            ? '还没有收藏项目'
            : scope === 'recent' && !search
              ? '还没有访问过项目'
              : '没有符合条件的项目'
        }}
      </h3>
      <span>
        {{
          scope === 'favorite'
            ? '点击项目右侧的星标，便可在这里快速打开。'
            : '可切换项目范围，或调整搜索条件。'
        }}
      </span>
    </div>
    <ul v-else class="project-rows">
      <li v-for="p in visible" :key="p.id">
        <input
          v-if="selecting"
          v-model="checked"
          type="checkbox"
          :value="p.id"
          :disabled="!p.can_manage"
          :aria-label="'选择 ' + p.name"
        />
        <RouterLink :to="'/project/' + p.id + '/overview'">
          <span class="project-icon">{{ (p.key || p.name).slice(0, 2).toUpperCase() }}</span>
          <span class="pr-name">
            <strong>{{ p.name }}</strong>
            <small>{{ p.description || p.key || '暂无描述' }}</small>
          </span>
          <span class="pr-count">{{ p.member_count }} 位成员</span>
          <span class="pr-progress">
            <small>{{ p.task_done }} / {{ p.task_count }} 个任务</small>
            <progress
              :aria-label="p.name + '任务完成进度'"
              :max="p.task_count || 1"
              :value="p.task_done"
            />
          </span>
          <span class="tag">{{ p.is_archived ? '已归档' : p.is_private ? '私有' : '公开' }}</span>
        </RouterLink>
        <button
          class="icon star"
          :aria-label="'收藏 ' + p.name"
          :aria-pressed="favoriteProjects.includes(p.id)"
          @click="toggleFavorite(p.id)"
        >
          <Star :size="17" />
        </button>
      </li>
    </ul>
    <div v-if="total > size" class="pager">
      <button :disabled="busy || !page" @click="page--">上一页</button>
      <span>{{ page + 1 }} / {{ Math.ceil(total / size) }}</span>
      <button :disabled="busy || (page + 1) * size >= total" @click="page++">下一页</button>
    </div>
    <dialog
      ref="confirm"
      @cancel="pending && $event.preventDefault()"
      aria-labelledby="project-bulk-title"
    >
      <h2 id="project-bulk-title">
        {{ archive ? '归档' : '恢复' }} {{ actionable.length }} 个项目？
      </h2>
      <ul>
        <li v-for="p in actionable" :key="p.id">{{ p.name }}</li>
      </ul>
      <p v-if="actionError" role="alert" class="error">{{ actionError }}</p>
      <div class="actions">
        <button :disabled="pending" @click="confirm?.close()">取消</button>
        <button class="primary" :disabled="pending" @click="apply">
          {{ pending ? '正在保存…' : '确认' + (archive ? '归档' : '恢复') }}
        </button>
      </div>
    </dialog>
  </section>
</template>
<style scoped>
.project-rows li,
.project-tools,
.project-tools label,
.batch-tools {
  display: flex;
  gap: 0.65rem;
  align-items: center;
}
.project-rows li {
  border-top: 1px solid var(--border);
}
.project-rows li > a {
  flex: 1;
  min-width: 0;
  border: 0;
}
.project-tools {
  margin-bottom: 0.85rem;
  flex-wrap: wrap;
}
.project-tools label {
  flex: 1;
  min-width: 11rem;
  color: var(--muted);
}
.project-tools input {
  width: 100%;
}
.project-tools select,
.batch-tools {
  font-size: 0.85rem;
}
.star {
  color: var(--muted);
}
.star[aria-pressed='true'] {
  color: var(--accent);
}
.star[aria-pressed='true'] svg {
  fill: currentColor;
}
.batch-tools {
  padding: 0.5rem 0;
}
</style>
