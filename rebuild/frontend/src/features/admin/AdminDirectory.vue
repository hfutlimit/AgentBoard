<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { api, profile } from '../../api'
import { date, query, useAction, useResource, write } from '../support'
type Directory = 'users' | 'projects' | 'audit'
interface Row {
  id: number
  created_at: string
  username?: string
  display_name?: string
  email?: string
  is_admin?: boolean
  name?: string
  key?: string
  description?: string
  member_count?: number
  is_private?: boolean
  is_archived?: boolean
  user_id?: number
  entity_type?: string
  entity_id?: number
  action?: string
  method?: string
  path?: string
  response_status?: number
  duration_ms?: number
}
interface Page {
  items: Row[]
  total: number
}
const props = defineProps<{ kind: Directory }>()
const route = useRoute(),
  router = useRouter(),
  act = useAction()
const sources = {
  users: '/api/admin/users',
  projects: '/api/admin/projects',
  audit: '/api/audit-logs'
}
const size = 25
const page = computed(() => Math.max(1, parseInt(String(route.query.page || 1), 10) || 1))
function goTo(n: number) {
  void router.replace({ query: { ...route.query, page: n > 1 ? n : undefined } })
}
const fields = [
  { id: 'user_id', name: '用户 ID', numeric: true },
  { id: 'project_id', name: '项目 ID', numeric: true },
  { id: 'entity_type', name: '实体类型', numeric: false },
  { id: 'entity_id', name: '实体 ID', numeric: true }
] as const
type Filters = Record<(typeof fields)[number]['id'] | 'action', string>
function fromQuery(): Filters {
  const value = (key: string) =>
    typeof route.query[key] === 'string' ? String(route.query[key]) : ''
  return {
    user_id: value('user_id'),
    project_id: value('project_id'),
    entity_type: value('entity_type'),
    entity_id: value('entity_id'),
    action: value('action')
  }
}
const filters = ref(fromQuery())
watch(
  () => route.query,
  () => {
    filters.value = fromQuery()
  }
)
function apply(reset = false) {
  const next = { ...route.query }
  for (const key of Object.keys(filters.value) as (keyof Filters)[])
    next[key] = reset ? null : String(filters.value[key] ?? '').trim() || null
  for (const key of Object.keys(next)) if (next[key] === null) delete next[key]
  delete next.page
  void router.replace({ query: next })
}
const source = computed(() =>
  query(sources[props.kind], {
    ...(props.kind === 'audit' ? fromQuery() : {}),
    limit: size,
    offset: (page.value - 1) * size
  })
)
const { data, error, loading, load } = useResource((signal) => api<Page>(source.value, { signal }))
watch(source, () => void load(), { immediate: true })
const lastPage = computed(() => Math.max(1, Math.ceil((data.value?.total ?? 0) / size)))
watch(data, (rows) => {
  if (rows && page.value > lastPage.value) goTo(lastPage.value)
})
function change(row: Row) {
  const removal = props.kind === 'projects'
  if (
    !confirm(
      removal
        ? '永久删除项目「' + row.name + '」及其中的工作项、文档和成员关系？'
        : '将「' + row.username + '」设为' + (row.is_admin ? '普通成员' : '管理员') + '？'
    )
  )
    return
  void act.run(
    async () => {
      if (removal) await write('/api/admin/projects/' + row.id, 'DELETE')
      else await write('/api/admin/users/' + row.id, 'PATCH', { is_admin: !row.is_admin })
      await load()
    },
    removal ? '项目已删除' : '账户角色已更新'
  )
}
</script>
<template>
  <section class="panel feature-stack">
    <form v-if="kind === 'audit'" class="toolbar" @submit.prevent="apply()">
      <label class="field">
        操作
        <select v-model="filters.action">
          <option value="">全部操作</option>
          <option v-for="m in ['GET', 'POST', 'PUT', 'PATCH', 'DELETE']" :key="m">{{ m }}</option>
        </select>
      </label>
      <label v-for="f in fields" :key="f.id" class="field">
        {{ f.name }}
        <input
          v-model="filters[f.id]"
          :type="f.numeric ? 'number' : 'text'"
          :min="f.numeric ? 1 : undefined"
        />
      </label>
      <button class="button primary">筛选</button>
      <button type="button" class="button" @click="apply(true)">重置</button>
    </form>
    <div class="row-head">
      <span class="meta" aria-live="polite">{{ data ? '共 ' + data.total + ' 条记录' : '' }}</span>
      <button class="button" :disabled="loading" @click="load">刷新</button>
    </div>
    <p class="error" v-if="error || act.error.value" role="alert">{{ error || act.error.value }}</p>
    <p v-if="act.feedback.value" class="feedback" role="status">{{ act.feedback.value }}</p>
    <p v-if="loading" class="empty" role="status">正在加载…</p>
    <p v-else-if="!error && !data?.items.length" class="empty">暂无符合条件的记录。</p>
    <div
      v-else-if="!error && data"
      class="table-wrap"
      tabindex="0"
      role="region"
      aria-label="管理记录，可横向滚动"
    >
      <table v-if="kind === 'users'">
        <thead>
          <tr>
            <th>ID</th>
            <th>用户名</th>
            <th>显示名</th>
            <th>邮箱</th>
            <th>角色</th>
            <th>注册时间</th>
            <th>操作</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="u in data.items" :key="u.id">
            <td>{{ u.id }}</td>
            <th scope="row">{{ u.username }}</th>
            <td>{{ u.display_name || '—' }}</td>
            <td>{{ u.email || '—' }}</td>
            <td>
              <span class="pill">{{ u.is_admin ? '管理员' : '普通用户' }}</span>
            </td>
            <td>{{ date(u.created_at) }}</td>
            <td>
              <button
                class="button"
                :disabled="act.pending.value || u.id === profile?.id"
                @click="change(u)"
              >
                {{
                  u.id === profile?.id ? '当前账户' : u.is_admin ? '移除管理员权限' : '设为管理员'
                }}
              </button>
            </td>
          </tr>
        </tbody>
      </table>
      <table v-else-if="kind === 'projects'">
        <thead>
          <tr>
            <th>ID</th>
            <th>项目</th>
            <th>短码</th>
            <th>描述</th>
            <th>可见性</th>
            <th>成员</th>
            <th>创建日期</th>
            <th>操作</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="p in data.items" :key="p.id">
            <td>{{ p.id }}</td>
            <th scope="row">
              <RouterLink class="text-link" :to="'/project/' + p.id + '/overview'">
                {{ p.name }}
              </RouterLink>
              <small v-if="p.is_archived" class="meta">· 已归档</small>
            </th>
            <td>{{ p.key || '—' }}</td>
            <td class="description">{{ p.description || '—' }}</td>
            <td>{{ p.is_private ? '私有' : '公开' }}</td>
            <td>{{ p.member_count ?? 0 }}</td>
            <td>{{ date(p.created_at) }}</td>
            <td>
              <button class="button danger" :disabled="act.pending.value" @click="change(p)">
                删除项目
              </button>
            </td>
          </tr>
        </tbody>
      </table>
      <table v-else>
        <thead>
          <tr>
            <th>时间</th>
            <th>操作</th>
            <th>路径</th>
            <th>用户</th>
            <th>实体</th>
            <th>结果</th>
            <th>耗时</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="a in data.items" :key="a.id">
            <td>{{ date(a.created_at) }}</td>
            <td>{{ a.method || a.action }}</td>
            <th class="description" scope="row">{{ a.path }}</th>
            <td>{{ a.user_id ?? '—' }}</td>
            <td>{{ a.entity_type || '—' }} {{ a.entity_id ? '#' + a.entity_id : '' }}</td>
            <td>{{ a.response_status ?? '—' }}</td>
            <td>{{ a.duration_ms != null ? a.duration_ms + ' ms' : '—' }}</td>
          </tr>
        </tbody>
      </table>
    </div>
    <div v-if="page > 1 || lastPage > 1" class="actions pagination">
      <button class="button" :disabled="page === 1 || loading" @click="goTo(page - 1)">
        上一页
      </button>
      <span>第 {{ page }} / {{ lastPage }} 页</span>
      <button class="button" :disabled="page >= lastPage || loading" @click="goTo(page + 1)">
        下一页
      </button>
    </div>
  </section>
</template>
<style scoped>
.table-wrap {
  overflow-x: auto;
  min-width: 0;
}
table {
  border-collapse: collapse;
  min-width: 100%;
  font-size: 0.87rem;
}
td,
th {
  text-align: left;
  white-space: nowrap;
  padding: 0.65rem 0.5rem;
  vertical-align: top;
  border-bottom: 1px solid var(--border);
}
thead th {
  font-size: 0.79rem;
  color: var(--muted);
  font-weight: 600;
}
td.description,
th.description {
  white-space: normal;
  overflow-wrap: anywhere;
  min-width: 10rem;
  max-width: 25rem;
}
.toolbar {
  align-items: end;
}
.toolbar .field {
  font-size: 0.8rem;
  max-width: 10rem;
}
.toolbar input {
  width: 100%;
}
</style>
