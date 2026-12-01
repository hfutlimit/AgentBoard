<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref, watch } from 'vue'
import { CloudOff, ListRestart } from 'lucide-vue-next'
import { offlineOwner, profile, sendOfflineWrite } from '../api'
import { flushQueue, listQueue, manage, observeQueue, type OfflineWrite } from './offlineQueue'
const owner = computed(() => {
  void profile.value
  return offlineOwner()
})
const rows = ref<OfflineWrite[]>([]),
  online = ref(navigator.onLine),
  expanded = ref(false),
  error = ref(''),
  synced = ref(0),
  now = ref(Date.now())
const confirm = ref<{ id: number; action: 'retry' | 'remove' }>(),
  busy = ref(false)
let version = 0,
  stop: () => void = () => {},
  clock: ReturnType<typeof setInterval> | undefined
const summary = computed(() => {
  if (!online.value)
    return rows.value.length ? '当前离线，' + rows.value.length + ' 项操作待处理' : '当前离线'
  if (rows.value[0]?.state === 'failed') return '离线队列有操作需要处理'
  if (rows.value[0]?.state === 'unknown' || isInterrupted(rows.value[0]))
    return '请核对上次提交结果'
  if (rows.value.length) return '正在同步离线操作 · ' + rows.value.length + ' 项'
  return synced.value ? '已同步 ' + synced.value + ' 项离线操作' : ''
})
function isInterrupted(row?: OfflineWrite) {
  return row?.state === 'sending' && now.value - row.updated >= 120_000
}
function stateName(r: OfflineWrite) {
  return isInterrupted(r)
    ? '提交中断，需核对'
    : { queued: '等待联网', sending: '正在提交', failed: '提交失败', unknown: '结果待确认' }[
        r.state
      ]
}
function actionName(r: OfflineWrite) {
  const part = r.path.split('/').filter(Boolean),
    area = part[1],
    id = part[2],
    sub = part[3]
  const resources: Record<string, string> = {
    projects: '项目',
    tasks: '任务',
    stories: 'Story',
    epics: 'Epic',
    sprints: '迭代',
    documents: '文档',
    proposals: '提案',
    comments: '评论',
    dependencies: '依赖'
  }
  const operations: Record<string, string> = {
    status: '变更状态',
    confirm: '确认',
    complete: '完成',
    activate: '开始',
    archive: '归档',
    unarchive: '恢复',
    spec: '追加规范',
    'bulk-update': '批量修改',
    'bulk-delete': '批量删除'
  }
  const methods: Record<string, string> = {
    POST: '创建',
    PATCH: '更新',
    PUT: '更新',
    DELETE: '删除'
  }
  const action = operations[sub] || operations[id] || methods[r.method] || r.method
  return (
    action +
    (resources[sub] || resources[area] || '记录') +
    (/^\d+$/.test(id || '') ? ' #' + id : '')
  )
}
async function refresh() {
  const account = offlineOwner(),
    ticket = ++version
  if (!account) {
    rows.value = []
    return
  }
  try {
    const values = await listQueue(account)
    if (ticket !== version || account !== offlineOwner()) return
    rows.value = values
    if (values[0]?.state === 'queued' && navigator.onLine && !busy.value) void sync(account)
  } catch (e) {
    if (ticket === version) error.value = e instanceof Error ? e.message : String(e)
  }
}
async function sync(account: string) {
  if (busy.value) return
  busy.value = true
  try {
    const count = await flushQueue(account, () => offlineOwner() === account, sendOfflineWrite)
    if (offlineOwner() === account && count) {
      synced.value += count
      window.dispatchEvent(new CustomEvent('agentboard:writes-synced', { detail: { count } }))
    }
  } catch (e) {
    error.value = e instanceof Error ? e.message : String(e)
  } finally {
    busy.value = false
  }
}
async function decide() {
  const account = offlineOwner(),
    pending = confirm.value
  if (!account || !pending) return
  try {
    await manage(account, pending.id, pending.action)
    confirm.value = undefined
    await refresh()
  } catch (e) {
    error.value = e instanceof Error ? e.message : String(e)
  }
}
function network() {
  online.value = navigator.onLine
  void refresh()
}
function closeFeedback() {
  synced.value = 0
  error.value = ''
  expanded.value = false
}
watch(
  owner,
  () => {
    confirm.value = undefined
    expanded.value = false
    error.value = ''
    synced.value = 0
    rows.value = []
    void refresh()
  },
  { immediate: true }
)
onMounted(() => {
  stop = observeQueue(refresh)
  window.addEventListener('online', network)
  window.addEventListener('offline', network)
  window.addEventListener('storage', network)
  clock = setInterval(() => {
    now.value = Date.now()
  }, 15_000)
})
onUnmounted(() => {
  stop()
  window.removeEventListener('online', network)
  window.removeEventListener('offline', network)
  window.removeEventListener('storage', network)
  clearInterval(clock)
  version++
})
</script>
<template>
  <aside v-if="summary || error" class="offline-banner" aria-label="离线操作">
    <div class="banner-top">
      <component :is="online ? ListRestart : CloudOff" :size="17" aria-hidden="true" />
      <strong role="status">{{ summary || '离线队列暂不可用' }}</strong>
      <button v-if="rows.length" :aria-expanded="expanded" @click="expanded = !expanded">
        {{ expanded ? '收起' : '查看操作' }}
      </button>
      <button v-if="!rows.length && online" @click="closeFeedback">关闭</button>
    </div>
    <p v-if="error" role="alert">{{ error }}</p>
    <ol v-if="expanded && rows.length">
      <li v-for="row in rows" :key="row.id">
        <div class="entry">
          <strong>{{ actionName(row) }}</strong>
          <span>{{ stateName(row) }}</span>
          <time>{{ new Date(row.created).toLocaleString() }}</time>
        </div>
        <code>{{ row.path }}</code>
        <p v-if="row.detail">{{ row.detail }}</p>
        <p v-if="row.state === 'unknown' || isInterrupted(row)">
          请先在原页面核对数据。若服务器已经完成该操作，选择移除记录。
        </p>
        <div v-if="confirm?.id === row.id" class="entry">
          <span>
            {{
              confirm.action === 'retry'
                ? '已核对服务器记录，重新提交此操作？'
                : '从本机队列移除这项操作？'
            }}
          </span>
          <button @click="decide">确认{{ confirm.action === 'retry' ? '重试' : '移除' }}</button>
          <button @click="confirm = undefined">取消</button>
        </div>
        <div v-else-if="row.state !== 'sending' || isInterrupted(row)" class="entry">
          <button v-if="row.state !== 'queued'" @click="confirm = { id: row.id, action: 'retry' }">
            核对后重试
          </button>
          <button @click="confirm = { id: row.id, action: 'remove' }">移除记录</button>
        </div>
      </li>
    </ol>
  </aside>
</template>
<style scoped>
.offline-banner {
  margin: 0.5rem 0;
  padding: 0.7rem 0.95rem;
  color: var(--text);
  background: var(--surface);
  border: 1px solid var(--border);
  border-left: 3px solid var(--accent);
  border-radius: 0.55rem;
}
.banner-top,
.entry {
  display: flex;
  align-items: center;
  gap: 0.6rem;
  flex-wrap: wrap;
}
.banner-top strong,
.entry strong {
  font-size: 0.87rem;
}
.banner-top button:first-of-type {
  margin-left: auto;
}
button {
  font: inherit;
  font-size: 0.8rem;
  padding: 0.3rem 0.55rem;
  background: var(--surface);
  border: 1px solid var(--border);
  color: var(--text);
  border-radius: 0.35rem;
  cursor: pointer;
}
.offline-banner ol {
  max-height: 18rem;
  overflow: auto;
  margin: 0.7rem 0 0.1rem;
  padding-left: 1.4rem;
}
.offline-banner li {
  padding: 0.5rem;
  border-top: 1px solid var(--border);
}
.entry span,
.entry time,
code,
p {
  font-size: 0.8rem;
  color: var(--muted);
}
.entry time {
  margin-left: auto;
}
p {
  margin: 0.3rem 0;
}
.entry + code {
  display: block;
  margin: 0.3rem 0;
  overflow-wrap: anywhere;
}
</style>
