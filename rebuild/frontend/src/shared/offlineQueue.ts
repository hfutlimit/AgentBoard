export type QueueState = 'queued' | 'sending' | 'failed' | 'unknown'
export interface OfflineWrite {
  id: number
  owner: string
  method: string
  path: string
  body?: string
  state: QueueState
  detail: string
  created: number
  updated: number
}
type StoredWrite = Omit<OfflineWrite, 'id'> & { id?: number }
type Mutation<T> = (rows: OfflineWrite[], store: IDBObjectStore) => T
const storeName = 'writes',
  eventName = 'agentboard:offline-queue-changed'
let database: Promise<IDBDatabase> | undefined
const channel = typeof BroadcastChannel === 'undefined' ? null : new BroadcastChannel(eventName)
function changed() {
  window.dispatchEvent(new Event(eventName))
}
type Receipt = Pick<OfflineWrite, 'owner' | 'id' | 'path' | 'method'>
const delivered = new Set<(value: Receipt) => void>()
function publishReceipt(receipt: Receipt) {
  for (const listener of delivered) listener(receipt)
}
export function onDelivered(listener: (value: Receipt) => void) {
  delivered.add(listener)
  return () => {
    delivered.delete(listener)
  }
}
channel?.addEventListener('message', (event) => {
  if (event.data?.receipt) publishReceipt(event.data.receipt)
  else changed()
})
function notify() {
  changed()
  channel?.postMessage(null)
}
export function observeQueue(listener: () => void) {
  window.addEventListener(eventName, listener)
  return () => window.removeEventListener(eventName, listener)
}

// Only human-facing JSON operations with a known route and plain JSON body may be persisted.
// Authorization and request headers are resolved from the current authenticated session at send time.
const collection = /^\/api\/(projects|tasks|epics|stories|sprints|documents|proposals)$/
const entity =
  /^\/api\/(projects|tasks|epics|stories|sprints|documents|proposals|comments|dependencies)\/\d+$/
const child =
  /^\/api\/(?:projects\/\d+\/(?:epics|sprints|documents|proposals)|epics\/\d+\/stories|stories\/\d+\/tasks|(?:tasks|stories|epics|documents)\/\d+\/comments|tasks\/\d+\/dependencies)$/
const command =
  /^\/api\/(?:stories\/\d+\/(?:confirm|complete)|sprints\/\d+\/(?:activate|complete)|tasks\/\d+\/spec\/append|tasks\/bulk-(?:update|delete)|projects\/\d+\/(?:archive|unarchive))$/
const sensitiveKey =
  /(?:password|passwd|token|secret|api[_-]?key|authorization|credential|webhook|private[_-]?key|cookie|auth[_-]?key)/i
function containsSensitiveField(value: unknown): boolean {
  if (!value || typeof value !== 'object') return false
  return Object.entries(value).some(
    ([key, v]) => sensitiveKey.test(key) || containsSensitiveField(v)
  )
}
export function queueable(
  path: string,
  method: string,
  body: BodyInit | null | undefined,
  headers: Headers
) {
  if (
    path.length > 240 ||
    path.includes('?') ||
    path.includes('#') ||
    [...headers.keys()].some((k) => !['content-type', 'accept'].includes(k))
  )
    return false
  const eligible =
    (method === 'POST' && (collection.test(path) || child.test(path) || command.test(path))) ||
    (['PATCH', 'DELETE', 'PUT'].includes(method) && entity.test(path)) ||
    (method === 'PUT' && /^\/api\/tasks\/\d+\/status$/.test(path))
  if (!eligible) return false
  if (body == null) return true
  if (typeof body !== 'string' || new Blob([body]).size > 256 * 1024) return false
  try {
    return !containsSensitiveField(JSON.parse(body))
  } catch {
    return false
  }
}
function open() {
  if (!database)
    database = new Promise<IDBDatabase>((resolve, reject) => {
      const r = indexedDB.open('agentboard-offline-v1', 1)
      r.onupgradeneeded = () => {
        const s = r.result.createObjectStore(storeName, { keyPath: 'id', autoIncrement: true })
        s.createIndex('owner', 'owner')
      }
      r.onsuccess = () => {
        const db = r.result
        db.onversionchange = () => {
          db.close()
          database = undefined
        }
        resolve(db)
      }
      r.onerror = () => reject(r.error || new Error('当前浏览器无法保存离线队列。'))
      r.onblocked = () => reject(new Error('请关闭旧版本工作台后重试。'))
    }).catch((e) => {
      database = undefined
      throw e
    })
  return database
}
async function transact<T>(
  owner: string,
  mode: IDBTransactionMode,
  mutation: Mutation<T>
): Promise<T> {
  const db = await open()
  return new Promise((resolve, reject) => {
    const tx = db.transaction(storeName, mode),
      s = tx.objectStore(storeName),
      req = s.index('owner').getAll(owner)
    let result: T, cause: unknown
    req.onsuccess = () => {
      try {
        result = mutation(
          (req.result as OfflineWrite[]).sort((a, b) => a.id - b.id),
          s
        )
      } catch (e) {
        cause = e
        tx.abort()
      }
    }
    tx.oncomplete = () => resolve(result)
    tx.onabort = () => reject(cause || tx.error || new Error('离线操作未能保存。'))
    tx.onerror = () => reject(cause || tx.error || new Error('浏览器存储不可用。'))
  })
}
export const listQueue = (owner: string) => transact(owner, 'readonly', (rows) => rows)
export async function enqueue(owner: string, path: string, method: string, body?: string) {
  const request = await transact(owner, 'readwrite', (rows, s) => {
    // Each user action gets its own ID. Equal payloads separated by
    // another edit (A -> B -> A) and identical comments are distinct writes.
    if (rows.length >= 50) throw new Error('此账户已有 50 项待处理操作，请先处理队列。')
    const now = Date.now()
    return s.add({
      owner,
      path,
      method,
      body,
      state: 'queued',
      detail: '',
      created: now,
      updated: now
    } satisfies StoredWrite)
  })
  notify()
  return Number(request.result)
}
async function lease(owner: string) {
  const entry = await transact(owner, 'readwrite', (rows, s) => {
    const row = rows[0]
    // Reading the head and marking it in the same transaction keeps tabs from replaying a write twice.
    if (!row || row.state !== 'queued') return
    row.state = 'sending'
    row.updated = Date.now()
    s.put(row)
    return row
  })
  if (entry) notify()
  return entry
}
async function settle(
  row: OfflineWrite,
  state: 'failed' | 'unknown' | 'done',
  detail = '',
  body?: string
) {
  await transact(row.owner, 'readwrite', (rows, s) => {
    const entry = rows.find((r) => r.id === row.id)
    if (!entry || entry.state !== 'sending' || entry.updated !== row.updated) return
    if (state === 'done') {
      s.delete(row.id)
      return
    }
    s.put({ ...entry, body: body ?? entry.body, state, detail, updated: Date.now() })
  })
  notify()
}
export async function manage(owner: string, id: number, action: 'retry' | 'remove') {
  await transact(owner, 'readwrite', (rows, s) => {
    const entry = rows.find((r) => r.id === id)
    if (!entry) return
    if (entry.state === 'sending' && Date.now() - entry.updated < 120_000)
      throw new Error('请求正在发送，请稍后处理。')
    if (action === 'remove') {
      s.delete(id)
      return
    }
    s.put({ ...entry, state: 'queued', detail: '', updated: Date.now() })
  })
  notify()
}
type Transport = (row: OfflineWrite, signal: AbortSignal) => Promise<unknown>
function partial(row: OfflineWrite, result: unknown) {
  if (!/\/tasks\/bulk-(?:update|delete)$/.test(row.path)) return undefined
  const value = result as { errors?: { task_id: number; error: string }[] } | null
  if (!Array.isArray(value?.errors)) throw new Error('批量响应缺少逐项结果。')
  if (!value.errors.length) return
  return {
    body: JSON.stringify({
      ...JSON.parse(row.body || '{}'),
      task_ids: value.errors.map((e) => e.task_id)
    }),
    detail: value.errors
      .map((e) => '#' + e.task_id + ' ' + e.error)
      .join('；')
      .slice(0, 1000)
  }
}
const active = new Set<string>()
export async function flushQueue(owner: string, stillOwner: () => boolean, send: Transport) {
  if (active.has(owner)) return 0
  let count = 0
  active.add(owner)
  try {
    while (stillOwner() && navigator.onLine) {
      const row = await lease(owner)
      if (!row) break
      const timer = new AbortController(),
        timeout = setTimeout(() => timer.abort(), 45_000)
      try {
        const response = await send(row, timer.signal),
          failed = partial(row, response)
        if (failed) {
          await settle(
            row,
            'failed',
            '部分任务提交失败，仅保留失败项。' + failed.detail,
            failed.body
          )
          break
        }
        await settle(row, 'done')
        const { path, method, id } = row
        const receipt = { owner, path, method, id }
        publishReceipt(receipt)
        channel?.postMessage({ receipt })
        count++
      } catch (e) {
        const status = e && typeof e === 'object' && 'status' in e ? Number(e.status) : 0
        const definitive = status >= 400 && status < 500 && status !== 408
        const detail = e instanceof Error ? e.message : '请求未得到完整响应。'
        await settle(row, definitive ? 'failed' : 'unknown', detail.slice(0, 1000))
        break
      } finally {
        clearTimeout(timeout)
      }
    }
  } finally {
    active.delete(owner)
  }
  return count
}
