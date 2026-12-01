export interface Project {
  id: number
  name: string
  key: string | null
  description: string
  can_manage: boolean
  is_private: boolean
  is_archived: boolean
  task_count: number
  task_done: number
  member_count: number
  last_activity_at: string | null
}

export interface Overview {
  counts: { projects: number; epics: number; stories: number; tasks: number; done_tasks: number }
  projects: { id: number; name: string; total: number; done: number; percent: number }[]
  status_distribution: { status: string; count: number }[]
  activity_7d: { day: string; count: number }[]
}

export const statusNames: Record<string, string> = {
  todo: '待处理',
  in_progress: '进行中',
  in_review: '审核中',
  blocked: '受阻',
  done: '已完成',
  cancelled: '已取消'
}
