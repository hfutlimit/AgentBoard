import { onScopeDispose, ref, shallowRef, watch } from 'vue'
import { api } from '../api'

export type Kind = 'epics' | 'stories' | 'tasks' | 'sprints'
export interface WorkItem {
  id: number
  title: string
  status: string
  description?: string
  goal?: string
  project_id?: number
  epic_id?: number
  story_id?: number | null
  sprint_id?: number | null
  priority?: string
  type?: string
  spec?: string
  labels?: string
  estimate?: number | null
  ready?: boolean
  blocked_by?: { task_id: number; title: string; status: string }[]
  assignee?: string | null
  assignee_id?: number | null
  due_date?: string | null
  created_at?: string
  updated_at?: string
  needs_design?: boolean
  in_kanban?: boolean
  tasks?: WorkItem[]
  start_date?: string | null
  end_date?: string | null
}
export interface Project {
  id: number
  name: string
  key?: string
  description?: string
  is_archived?: boolean
  is_private?: boolean
  membership_role?: string
}
export interface Discussion {
  id: number
  author: string
  content: string
  created_at: string
}
export interface Member {
  user_id: number
  username?: string
  role: string
}
export interface Schedule {
  id: number
  title: string
  schedule_type: string
  cron_expr?: string
  enabled: boolean
  agent?: string
}
export const names: Record<Kind, string> = {
  epics: 'Epic',
  stories: 'Story',
  tasks: '任务',
  sprints: '迭代'
}
export const typeLabels: Record<string, string> = {
  dev: '开发',
  bug: '缺陷',
  qa: '测试',
  design: '设计'
}
export const priorities: Record<string, string> = {
  highest: '最高',
  high: '高',
  medium: '中',
  low: '低',
  lowest: '最低'
}
export const statuses: Record<string, string> = {
  todo: '待办',
  backlog: '待规划',
  confirmed: '已确认',
  in_progress: '进行中',
  in_review: '评审中',
  done: '已完成',
  blocked: '已阻塞',
  planning: '规划中',
  active: '进行中',
  completed: '已完成',
  in_design: '设计中',
  testing: '测试中',
  verifying: '验证中',
  pending: '待执行',
  failed: '失败',
  success: '成功'
}
export const transitions: Record<string, string[]> = {
  todo: ['in_progress', 'blocked'],
  in_progress: ['in_review', 'todo', 'blocked'],
  in_review: ['done', 'in_progress', 'blocked'],
  done: ['in_progress', 'blocked'],
  blocked: ['todo', 'in_progress', 'in_review', 'done']
}
export const reasons: Record<string, Record<string, string>> = {
  done: { completed: '已完成', withdrawn: '已撤回' },
  blocked: {
    blocked_by_other_ticket: '被其他工单阻塞',
    pending_requirement_change: '等待需求变更',
    workflow_failed: '自动流程失败',
    workflow_cancelled: '自动流程已取消',
    rework_limit_reached: '达到返工上限',
    out_of_scope: '超出范围',
    insufficient_agents: '可用执行实例不足',
    legacy: '历史阻塞',
    duplicate: '重复'
  }
}
export function label(status: string) {
  return statuses[status] || status
}
export function displayError(error: unknown) {
  return error instanceof Error ? error.message : String(error)
}
export function entityLink(pid: number, kind: Kind, id: number) {
  return `/project/${pid}/${kind}/${id}`
}
export function write<T>(path: string, method: string, body?: unknown) {
  return api<T>(path, {
    method,
    ...(body === undefined
      ? {}
      : { headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) })
  })
}
export function items<T>(response: T[] | { items: T[] }) {
  return Array.isArray(response) ? response : response.items
}
export async function projectMembers(project: number, signal: AbortSignal) {
  const seen = new Map<number, Member>()
  let offset = 0
  while (!signal.aborted) {
    const page = await api<{ items: Member[]; total: number } | Member[]>(
      `/api/projects/${project}/members?limit=200&offset=${offset}`,
      { signal }
    )
    const rows = items(page),
      previous = seen.size
    for (const row of rows) seen.set(row.user_id, row)
    offset += rows.length
    if (previous === seen.size || (Array.isArray(page) ? rows.length < 200 : offset >= page.total))
      break
  }
  return [...seen.values()]
}
export async function downloadJson(path: string, filename: string) {
  const data = await api(path),
    url = URL.createObjectURL(
      new Blob([JSON.stringify(data, null, 2)], { type: 'application/json;charset=utf-8' })
    )
  const a = document.createElement('a')
  a.href = url
  a.download = filename
  a.click()
  setTimeout(() => URL.revokeObjectURL(url), 1000)
}
export function updateRows(rows: WorkItem[], ids: number[], patch: Partial<WorkItem> | null) {
  const changed = new Set(ids)
  return rows.flatMap((row) =>
    changed.has(row.id) ? (patch ? [{ ...row, ...patch }] : []) :
      (row.blocked_by && (!patch || patch.status === 'done'))
        ? [{ ...row, blocked_by: row.blocked_by.filter(p => !changed.has(p.task_id)) }]
        : [row]
  )
}
export function useResource<T>(key: () => string, read: (signal: AbortSignal) => Promise<T>) {
  const data = shallowRef<T>()
  const error = ref(''),
    loading = ref(false)
  let active: AbortController | undefined
  async function reload() {
    active?.abort()
    const request = (active = new AbortController())
    loading.value = true
    error.value = ''
    try {
      const result = await read(request.signal)
      if (!request.signal.aborted) data.value = result
    } catch (e) {
      if (!request.signal.aborted) error.value = displayError(e)
    } finally {
      if (!request.signal.aborted) loading.value = false
    }
  }
  watch(
    key,
    () => {
      data.value = undefined
      void reload()
    },
    { immediate: true }
  )
  onScopeDispose(() => active?.abort())
  return { data, error, loading, reload }
}
