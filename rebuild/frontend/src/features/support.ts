import { onScopeDispose, ref, shallowRef } from 'vue'
import { api } from '../api'

export interface ProjectChoice {
  id: number
  name: string
}
export interface LibraryItem {
  id: number
  project_id: number
  title: string
  content: string
  status: string
  epic_id?: number | null
  story_id?: number | null
  preview?: string
  author?: string
  comment_count?: number
  type?: string
  current_revision_number?: number
  current_round?: number
  converged_spec?: string
  error?: string
  folder_id?: number | null
  updated_at: string
}
export interface Folder {
  id: number
  name: string
  parent_id: number | null
}
export interface Collection<T> {
  items: T[]
  total?: number
}
export function rows<T>(data: T[] | Collection<T>): T[] {
  return Array.isArray(data) ? data : data.items
}
export function list<T>(path: string, signal?: AbortSignal) {
  return api<T[] | Collection<T>>(path, { signal }).then(rows)
}

/** Read paginated option endpoints without silently omitting projects, members or work items. */
export async function allOptions<T>(
  path: string,
  signal: AbortSignal,
  params: Record<string, string> = {}
) {
  const result: T[] = []
  const size = 200
  while (!signal.aborted) {
    const response = await api<T[] | Collection<T>>(
      query(path, { ...params, limit: size, offset: result.length }),
      { signal }
    )
    const page = rows(response)
    result.push(...page)
    if (
      !page.length ||
      (!Array.isArray(response) && response.total !== undefined
        ? result.length >= response.total
        : page.length < size)
    )
      break
  }
  return result
}
export function write<T>(path: string, method: string, body?: unknown) {
  return api<T>(path, {
    method,
    ...(body === undefined
      ? {}
      : { body: JSON.stringify(body), headers: { 'Content-Type': 'application/json' } })
  })
}
export function query(
  path: string,
  params: Record<string, string | number | boolean | undefined | null>
) {
  const search = new URLSearchParams()
  for (const [key, value] of Object.entries(params)) {
    if (value !== undefined && value !== null && value !== '') search.set(key, String(value))
  }
  return search.size ? path + '?' + search.toString() : path
}
export function useResource<T>(fetcher: (signal: AbortSignal) => Promise<T>) {
  const data = shallowRef<T>()
  const loading = ref(false)
  const error = ref('')
  let controller: AbortController | undefined
  async function load() {
    controller?.abort()
    const request = new AbortController()
    controller = request
    loading.value = true
    error.value = ''
    try {
      const value = await fetcher(request.signal)
      if (!request.signal.aborted) data.value = value
    } catch (reason) {
      if (!request.signal.aborted) error.value = message(reason)
    } finally {
      if (!request.signal.aborted) loading.value = false
    }
  }
  onScopeDispose(() => controller?.abort())
  return { data, error, loading, load }
}
export function useAction() {
  const pending = ref(false)
  const error = ref('')
  const feedback = ref('')
  async function run(action: () => Promise<void>, success = '') {
    if (pending.value) return
    pending.value = true
    error.value = ''
    feedback.value = ''
    try {
      await action()
      if (success) feedback.value = success
    } catch (reason) {
      error.value = message(reason)
    } finally {
      pending.value = false
    }
  }
  return { pending, error, feedback, run }
}
function message(reason: unknown) {
  return reason instanceof Error ? reason.message : String(reason)
}
const captions: Record<string, string> = {
  draft: '草稿',
  in_review: '评审中',
  approved: '已批准',
  cancelled: '已取消',
  memory: '记忆',
  plan: '计划',
  knowledge: '知识',
  design: '设计',
  pending: '待开始',
  queued: '排队中',
  analyzing: '分析中',
  awaiting: '待答复',
  answered: '已答复',
  converged: '已收敛',
  story_created: '已生成 Story',
  ticket_preparing: '生成工单中',
  ticket_created: '已生成工单',
  failed: '失败',
  processing: '处理中',
  done: '已完成'
}
export function label(key?: string) {
  return key ? (captions[key] ?? key) : '—'
}
export function date(value?: string | null) {
  if (!value) return '—'
  const time = new Date(/(?:Z|[+-]\d\d:\d\d)$/.test(value) ? value : value + 'Z')
  return Number.isNaN(time.getTime())
    ? value
    : new Intl.DateTimeFormat('zh-CN', { dateStyle: 'medium', timeStyle: 'short' }).format(time)
}
export const documentTypes = ['plan', 'design', 'knowledge', 'memory']
export const documentStates = ['draft', 'in_review', 'approved', 'cancelled']
export const proposalStates = [
  'pending',
  'queued',
  'analyzing',
  'awaiting',
  'answered',
  'converged',
  'ticket_preparing',
  'ticket_created',
  'failed',
  'cancelled',
  'draft',
  'story_created'
]
