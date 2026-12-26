import { ref } from 'vue'
import { enqueue, queueable, type OfflineWrite } from './shared/offlineQueue'

export interface Profile {
  id: number
  username: string
  display_name?: string
  is_admin: boolean
}

export const profile = ref<Profile | null>(null)
const tokenKey = 'agentboard_token'
let verifiedToken: string | null = null

export function offlineOwner() {
  const user = profile.value
  return user && verifiedToken && verifiedToken === localStorage.getItem(tokenKey)
    ? user.id + ':' + user.username
    : null
}

export class QueuedWrite extends Error {
  constructor(readonly id: number) {
    super('已保存在离线队列。恢复联网后会依次提交，可在离线操作面板查看进度。')
  }
}

export class ApiError extends Error {
  constructor(
    readonly status: number,
    message: string,
    readonly requestId: string | null
  ) {
    super(requestId ? `${message} · 请求 ${requestId}` : message)
  }
}

export function clearSession() {
  localStorage.removeItem(tokenKey)
  verifiedToken = null
  profile.value = null
}

export async function api<T>(path: string, options: RequestInit = {}): Promise<T> {
  if (!path.startsWith('/api/')) throw new Error('无效的 API 路径')
  const method = (options.method || 'GET').toUpperCase()
  if (
    method !== 'GET' &&
    profile.value &&
    verifiedToken !== localStorage.getItem(tokenKey) &&
    !path.startsWith('/api/auth/')
  )
    throw new ApiError(401, '登录账户已在其他标签页更改，请刷新后再提交。', null)
  if (!navigator.onLine && ['POST', 'PATCH', 'PUT', 'DELETE'].includes(method)) {
    const owner = offlineOwner()
    if (options.signal?.aborted) throw new DOMException('请求已取消', 'AbortError')
    if (!owner || !queueable(path, method, options.body, new Headers(options.headers)))
      throw new Error('此操作需要联网，请恢复网络后提交。')
    const id = await enqueue(owner, path, method, typeof options.body === 'string' ? options.body : undefined)
    throw new QueuedWrite(id)
  }
  return request<T>(path, options)
}
async function request<T>(path: string, options: RequestInit): Promise<T> {
  const headers = new Headers(options.headers)
  const token = localStorage.getItem(tokenKey)
  if (token) headers.set('Authorization', `Bearer ${token}`)
  if (typeof options.body === 'string' && !headers.has('Content-Type'))
    headers.set('Content-Type', 'application/json')
  let res: Response
  try {
    res = await fetch(path, { ...options, headers, redirect: 'error' })
  } catch (e) {
    if (!options.signal?.aborted && options.method && options.method.toUpperCase() !== 'GET')
      throw new Error('连接中断，服务器处理结果尚未确认。请核对当前记录后再提交。')
    throw e
  }
  if (!res.ok) {
    const error = await res.json().catch(() => ({}))
    const detail = Array.isArray(error.detail)
      ? error.detail.map((item: { msg?: string }) => item.msg).join('、')
      : error.detail
    if (res.status === 401 && token && token === localStorage.getItem(tokenKey)) {
      clearSession()
      window.dispatchEvent(new Event('session-expired'))
    }
    throw new ApiError(
      res.status,
      (typeof detail === 'object' ? detail?.message : detail) || error.title || `请求失败（HTTP ${res.status}）`,
      res.headers.get('x-request-id')
    )
  }
  if (res.status === 204) return undefined as T
  const body = await res.text()
  return body ? (JSON.parse(body) as T) : (undefined as T)
}
export async function sendOfflineWrite(row: OfflineWrite, signal: AbortSignal) {
  if (offlineOwner() !== row.owner) throw new ApiError(401, '请使用原账户登录。', null)
  if (!queueable(row.path, row.method, row.body, new Headers()))
    throw new ApiError(422, '此操作需要在原页面重新提交。', null)
  return request<unknown>(row.path, { method: row.method, body: row.body, signal })
}

export async function signIn(username: string, password: string, register: boolean) {
  const result = await api<{ token: string }>(register ? '/api/auth/register' : '/api/auth/login', {
    method: 'POST',
    body: JSON.stringify({ username, password })
  })
  localStorage.setItem(tokenKey, result.token)
  await verifyProfile(result.token)
}
async function verifyProfile(token: string) {
  const user = await api<Profile>('/api/auth/me')
  if (token === localStorage.getItem(tokenKey)) {
    verifiedToken = token
    profile.value = user
  }
}

export async function restoreSession() {
  const token = localStorage.getItem(tokenKey)
  if (!token) return
  try {
    await verifyProfile(token)
  } catch (error) {
    if (!(error instanceof ApiError && error.status === 401)) throw error
  }
}
