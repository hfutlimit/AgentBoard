<script setup lang="ts">
import { computed, ref, watch, onScopeDispose } from 'vue'
import { useRoute } from 'vue-router'
import { Activity, Bot, RefreshCw } from 'lucide-vue-next'
import { api } from '../api'
import MarkdownText from '../shared/MarkdownText.vue'
interface Sample {
  utc: string
  method: string
  route: string
  status: number
  elapsed_ms: number
  request_id: string
}
interface Metrics {
  requests: number
  errors: number
  mean_ms: number
  p95_ms: number
  uptime_seconds: number
  audit?: { queued: number; persisted: number; retry_count: number }
  recent: Sample[]
}
interface Reply {
  answer: string
  model: string
  snapshot: { measured_at: string }
}
const metrics = ref<Metrics>(),
  provider = ref<{ configured: boolean; model: string }>()
const question = ref(''),
  reply = ref<Reply>(),
  asked = ref(''),
  pending = ref(false),
  loading = ref(false)
const error = ref(''),
  modelError = ref(''),
  filter = ref('')
const route = useRoute()
const assistantView = computed(() => route.query.panel === 'assistant')
const autoRefresh = ref(false)
const measuredAt = ref('')
const filteredSamples = computed(() =>
  (metrics.value?.recent || []).filter((item) =>
    (item.method + ' ' + item.route + ' ' + item.status + ' ' + item.request_id)
      .toLowerCase()
      .includes(filter.value.trim().toLowerCase())
  )
)
const ctl = new AbortController()
onScopeDispose(() => ctl.abort())
async function load() {
  if (loading.value) return
  loading.value = true
  error.value = ''
  try {
    metrics.value = await api<Metrics>('/api/admin/telemetry', { signal: ctl.signal })
    measuredAt.value = new Date().toLocaleTimeString()
    if (assistantView.value)
      provider.value = await api<{ configured: boolean; model: string }>('/api/admin/assistant', {
        signal: ctl.signal
      })
  } catch (e) {
    if (!ctl.signal.aborted) error.value = (e as Error).message
  } finally {
    loading.value = false
  }
}
async function ask() {
  if (!question.value.trim() || pending.value) return
  pending.value = true
  modelError.value = ''
  reply.value = undefined
  asked.value = question.value.trim()
  try {
    reply.value = await api<Reply>('/api/admin/assistant', {
      method: 'POST',
      body: JSON.stringify({ question: asked.value }),
      signal: ctl.signal
    })
  } catch (e) {
    if (!ctl.signal.aborted) modelError.value = (e as Error).message
  } finally {
    pending.value = false
  }
}
watch(assistantView, load, { immediate: true })
watch(autoRefresh, (enabled, _, cleanup) => {
  if (!enabled) return
  const timer = window.setInterval(() => {
    if (!document.hidden) void load()
  }, 15000)
  cleanup(() => clearInterval(timer))
})
</script>
<template>
  <div class="page">
    <div class="page-heading">
      <div>
        <h1>{{ assistantView ? '管理员助手' : '运行监控' }}</h1>
        <p>查看服务性能，按请求编号定位问题。</p>
      </div>
      <div class="actions">
        <label class="auto">
          <input v-model="autoRefresh" type="checkbox" />
          每 15 秒刷新
        </label>
        <button @click="load" :disabled="loading">
          <RefreshCw :size="15" />
          刷新
        </button>
      </div>
    </div>
    <p v-if="error" role="alert" class="error">{{ error }}</p>
    <p v-if="loading" role="status">正在读取运行指标…</p>
    <template v-if="metrics">
      <div class="stat-grid">
        <div
          class="stat-card"
          v-for="s in [
            { label: '累计请求', value: metrics.requests },
            { label: '服务端错误（5xx）', value: metrics.errors },
            { label: '平均耗时', value: metrics.mean_ms + ' ms' },
            { label: '近期 P95', value: metrics.p95_ms + ' ms' }
          ]"
          :key="s.label"
        >
          <div>
            <span>{{ s.label }}</span>
            <strong>{{ s.value }}</strong>
          </div>
        </div>
      </div>
      <div class="op-grid" :class="{ single: !assistantView }">
        <section v-if="assistantView" class="panel assistant">
          <h2>
            <Bot :size="20" />
            管理员助手
          </h2>
          <p class="muted">{{ provider?.model }} · 只读分析</p>
          <template v-if="provider?.configured">
            <form @submit.prevent="ask">
              <label>
                想了解什么？
                <textarea
                  v-model="question"
                  placeholder="例如，当前数据足以判断服务变慢了吗？"
                  required
                  maxlength="2000"
                  rows="3"
                />
              </label>
              <small>将问题及请求、耗时、任务数量等汇总指标发送给 WorkBuddy。</small>
              <button class="primary" :disabled="pending || !question.trim()">
                {{ pending ? '正在分析…' : '分析当前快照' }}
              </button>
            </form>
          </template>
          <p v-else>
            请在服务端设置
            <code>WorkBuddy__ApiKey</code>
            并重启服务。
          </p>
          <p v-if="modelError" class="error" role="alert">{{ modelError }}</p>
          <div v-if="reply" aria-live="polite" class="answer">
            <strong>{{ asked }}</strong>
            <MarkdownText :text="reply.answer" />
            <small>
              {{ reply.model }} · {{ new Date(reply.snapshot.measured_at).toLocaleString() }}
            </small>
          </div>
        </section>
        <section class="panel request-log">
          <h2>
            <Activity :size="19" />
            最近请求
          </h2>
          <p class="muted">
            最近 50 条请求 · P95 取最近 256 次请求 · 服务已运行
            {{ Math.floor(metrics.uptime_seconds / 60) }} 分钟 · 更新于 {{ measuredAt }}
          </p>
          <label>
            筛选请求
            <input v-model="filter" placeholder="路径、状态码或请求编号" />
          </label>
          <p v-if="metrics.audit" class="audit-health">
            审计已入库 {{ metrics.audit.persisted }} 条 · 排队 {{ metrics.audit.queued }} 条 ·
            写入重试 {{ metrics.audit.retry_count }} 次
          </p>
          <div class="log-table">
            <table>
              <thead>
                <tr>
                  <th>请求 / 时间</th>
                  <th>状态</th>
                  <th>耗时</th>
                </tr>
              </thead>
              <tbody>
                <tr v-for="s in filteredSamples" :key="s.utc + s.request_id">
                  <td>
                    <strong>{{ s.method }} {{ s.route }}</strong>
                    <small>{{ new Date(s.utc).toLocaleTimeString() }} · {{ s.request_id }}</small>
                  </td>
                  <td :class="{ 'failed-status': s.status >= 500 }">{{ s.status }}</td>
                  <td>{{ s.elapsed_ms }} ms</td>
                </tr>
                <tr v-if="!filteredSamples.length">
                  <td colspan="3">当前筛选范围没有请求记录。</td>
                </tr>
              </tbody>
            </table>
          </div>
        </section>
      </div>
    </template>
  </div>
</template>
<style scoped>
.audit-health {
  margin: 0.65rem 0;
  color: var(--muted);
  font-size: 0.83rem;
}
.failed-status {
  font-weight: 700;
  text-decoration: underline;
  text-decoration-color: #cf6943;
  text-decoration-thickness: 2px;
}
.op-grid.single {
  grid-template-columns: minmax(0, 1fr);
}
.auto {
  display: flex;
  align-items: center;
  gap: 0.4rem;
}
.request-log > p {
  font-size: 0.86rem;
}
@media (max-width: 600px) {
  .page-heading {
    flex-wrap: wrap;
  }
}
.op-grid {
  display: grid;
  grid-template-columns: minmax(0, 1fr) minmax(0, 1.35fr);
  align-items: start;
  gap: 16px;
}
.assistant h2,
.request-log h2 {
  display: flex;
  align-items: center;
  gap: 8px;
}
.assistant form {
  display: grid;
  gap: 10px;
}
.assistant .primary {
  justify-self: start;
}
.answer {
  border-top: 1px solid var(--border);
  margin-top: 16px;
  padding-top: 14px;
}
.answer strong {
  display: block;
  margin-bottom: 10px;
}
.log-table {
  max-height: 540px;
  overflow: auto;
  margin-top: 12px;
}
.log-table table {
  width: 100%;
  border-collapse: collapse;
  font-size: 0.84rem;
}
.log-table th,
.log-table td {
  text-align: left;
  padding: 8px 5px;
  border-bottom: 1px solid var(--border);
}
.log-table td:first-child {
  overflow-wrap: anywhere;
}
.log-table small,
.log-table strong {
  display: block;
}
.log-table th {
  position: sticky;
  top: 0;
  background: var(--surface);
}
.stat-card strong {
  font-size: clamp(1.15rem, 2vw, 1.8rem);
}
@media (max-width: 1000px) {
  .op-grid {
    grid-template-columns: 1fr;
  }
}
</style>
