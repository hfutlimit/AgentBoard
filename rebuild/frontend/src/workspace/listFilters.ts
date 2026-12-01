import { priorities, typeLabels, label, type WorkItem } from './board'

export const dueLabels: Record<string, string> = {
  overdue: '已逾期',
  today: '今天截止',
  week: '未来七天',
  later: '更晚',
  none: '无截止日期'
}
export const sortLabels: Record<string, string> = {
  created_at: '创建时间',
  updated_at: '更新时间',
  priority: '优先级',
  title: '标题',
  status: '状态',
  due_date: '截止日期',
  assignee: '指派人'
}
export const groupLabels: Record<string, string> = {
  none: '不分组',
  status: '状态',
  type: '类型',
  assignee: '指派人',
  priority: '优先级',
  due: '截止日期'
}
export interface Filters {
  search: string
  statuses: string[]
  types: string[]
  priorities: string[]
  assignees: string[]
  due: string
  tag: string
  mineOnly: boolean
  sortKey: string
  sortOrder: string
  groupBy: string
}
export interface Preset extends Filters {
  id: string
  name: string
  isDefault: boolean
}
export function normalize(value: unknown): Filters {
  const raw = (value && typeof value === 'object' ? value : {}) as Record<string, unknown>
  const list = (plural: string, single: string): string[] => {
    const v = raw[plural] ?? raw[single]
    return Array.isArray(v)
      ? v.filter((x) => typeof x === 'string').slice(0, 100)
      : typeof v === 'string' && v
        ? [v]
        : []
  }
  const str = (key: string, fallback = '') =>
    typeof raw[key] === 'string' ? String(raw[key]).slice(0, 500) : fallback
  const oldSort = str('order')
  return {
    search: str('search', str('query')),
    statuses: list('statuses', 'status'),
    types: list('types', 'type'),
    priorities: list('priorities', 'priority'),
    assignees: list('assignees', 'assignee'),
    due: str('due'),
    tag: str('tag'),
    mineOnly: raw.mineOnly === true,
    sortKey: str('sortKey', oldSort === 'title' || oldSort === 'priority' ? oldSort : 'created_at'),
    sortOrder: str('sortOrder', 'desc'),
    groupBy: str('groupBy', 'none')
  }
}
export function dueBucket(row: WorkItem, today = new Date()) {
  if (!row.due_date) return 'none'
  const day = Date.parse(row.due_date.slice(0, 10) + 'T00:00:00Z')
  if (!Number.isFinite(day)) return 'none'
  const delta = Math.round(
    (day - Date.UTC(today.getFullYear(), today.getMonth(), today.getDate())) / 86400000
  )
  return delta < 0 ? 'overdue' : delta === 0 ? 'today' : delta <= 7 ? 'week' : 'later'
}
export function tags(row: WorkItem): string[] {
  try {
    const values = Array.isArray(row.labels) ? row.labels : JSON.parse(row.labels || '[]')
    return Array.isArray(values) ? values.filter((v) => typeof v === 'string') : []
  } catch {
    return []
  }
}
export function filteredRows(
  rows: WorkItem[],
  f: Filters,
  actor?: number,
  members: Record<string, string> = {}
) {
  const query = f.search.trim().toLocaleLowerCase()
  const includes = (options: string[], value: string) => !options.length || options.includes(value)
  const filtered = rows.filter(
    (t) =>
      includes(f.statuses, t.status) &&
      includes(f.types, t.type || '') &&
      includes(f.priorities, t.priority || '') &&
      includes(f.assignees, String(t.assignee_id ?? 'unassigned')) &&
      (!f.mineOnly || t.assignee_id === actor) &&
      (!f.due || (dueBucket(t) === f.due && (f.due !== 'overdue' || t.status !== 'done'))) &&
      (!f.tag || tags(t).includes(f.tag)) &&
      (!query ||
        [t.title, '#' + t.id, t.description, t.spec].some((v) =>
          v?.toLocaleLowerCase().includes(query)
        ))
  )
  const ranks = Object.keys(priorities)
  const val = (t: WorkItem): string | number => {
    switch (f.sortKey) {
      case 'updated_at':
        return t.updated_at || t.created_at || ''
      case 'priority':
        return ranks.length - ranks.indexOf(t.priority || 'medium')
      case 'title':
        return t.title
      case 'due_date':
        return t.due_date || ''
      case 'status':
        return label(t.status)
      case 'assignee':
        return members[String(t.assignee_id)] || String(t.assignee_id ?? '')
      default:
        return t.created_at || t.id
    }
  }
  return filtered.sort((a, b) => {
    const av = val(a),
      bv = val(b)
    if (f.sortKey === 'due_date' && (!av || !bv)) return Number(!av) - Number(!bv)
    const compared =
      typeof av === 'number' && typeof bv === 'number'
        ? av - bv
        : String(av).localeCompare(String(bv), 'zh', { numeric: true })
    return (f.sortOrder === 'asc' ? 1 : -1) * (compared || a.id - b.id)
  })
}
export function groupName(t: WorkItem, by: string, members: Record<string, string>) {
  switch (by) {
    case 'status':
      return label(t.status)
    case 'type':
      return typeLabels[t.type || ''] || '未分类'
    case 'priority':
      return priorities[t.priority || 'medium'] + '优先级'
    case 'assignee':
      return t.assignee_id ? members[String(t.assignee_id)] || '用户 #' + t.assignee_id : '未指派'
    case 'due':
      return dueLabels[dueBucket(t)]
    default:
      return ''
  }
}
