<script setup lang="ts">
import { computed, onMounted, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { api } from '../../api'
import { allOptions, query, useResource } from '../support'
import type { ProjectChoice } from '../support'
interface DailyCount {
  day: string
  count: number
}
interface Statistics {
  total: number
  done: number
  active: number
  backlog: number
  daily_created: DailyCount[]
  daily_done: DailyCount[]
  since: string
  until: string
}
type Period = 'day' | 'week' | 'month'
interface Bucket {
  day: string
  created: number
  done: number
}
const route = useRoute(),
  router = useRouter()
const periods = [
  { id: 'day', name: '日' },
  { id: 'week', name: '周' },
  { id: 'month', name: '月' }
] as const
const project = computed({
  get: () => Number(route.query.project_id) || 0,
  set: (id: number) =>
    void router.replace({ query: { ...route.query, project_id: id || undefined } })
})
const period = computed<Period>(() => periods.find((p) => p.id === route.query.period)?.id ?? 'day')
function setPeriod(id: Period) {
  void router.replace({ query: { ...route.query, period: id === 'day' ? undefined : id } })
}
const projects = useResource((signal) => allOptions<ProjectChoice>('/api/admin/projects', signal))
const stats = useResource((signal) =>
  api<Statistics>(
    query('/api/admin/reporting/task-statistics', { project_id: project.value || undefined }),
    {
      signal
    }
  )
)
onMounted(projects.load)
watch(project, () => void stats.load(), { immediate: true })
function bucket(day: string, granularity: Period) {
  if (granularity === 'day') return day
  if (granularity === 'month') return day.slice(0, 7)
  const date = new Date(day + 'T00:00:00Z')
  date.setUTCDate(date.getUTCDate() - ((date.getUTCDay() + 6) % 7))
  return date.toISOString().slice(0, 10)
}
const trend = computed(() => {
  const source = stats.data.value,
    buckets = new Map<string, Bucket>()
  if (!source) return []
  function accumulate(counts: DailyCount[], field: 'created' | 'done') {
    for (const sample of counts) {
      const key = bucket(sample.day, period.value)
      const row = buckets.get(key) ?? { day: key, created: 0, done: 0 }
      row[field] += sample.count
      buckets.set(key, row)
    }
  }
  accumulate(source.daily_created, 'created')
  accumulate(source.daily_done, 'done')
  return [...buckets.values()].sort((a, b) => a.day.localeCompare(b.day))
})
const peak = computed(() => Math.max(1, ...trend.value.flatMap((row) => [row.created, row.done])))
const rate = computed(() =>
  stats.data.value?.total
    ? ((stats.data.value.done / stats.data.value.total) * 100).toLocaleString('zh-CN', {
        maximumFractionDigits: 1
      }) + '%'
    : '0%'
)
</script>
<template>
  <div class="feature-stack">
    <section class="panel feature-stack">
      <div class="row-head">
        <h2>任务概况</h2>
        <div class="toolbar">
          <select v-model.number="project" aria-label="统计项目">
            <option :value="0">全部项目</option>
            <option v-for="p in projects.data.value" :key="p.id" :value="p.id">{{ p.name }}</option>
          </select>
          <button class="button" :disabled="stats.loading.value" @click="stats.load">
            刷新统计
          </button>
        </div>
      </div>
      <p v-if="projects.error.value" class="error" role="alert">
        {{ projects.error.value }}
        <button class="button" @click="projects.load">重试项目列表</button>
      </p>
      <p v-if="stats.error.value" class="error" role="alert">{{ stats.error.value }}</p>
      <p v-else-if="stats.loading.value" class="meta" role="status">正在读取任务统计…</p>
      <dl v-else-if="stats.data.value" class="totals">
        <div>
          <dt>任务总数</dt>
          <dd>{{ stats.data.value.total }}</dd>
        </div>
        <div>
          <dt>已完成</dt>
          <dd>{{ stats.data.value.done }}</dd>
        </div>
        <div>
          <dt>进行中及评审中</dt>
          <dd>{{ stats.data.value.active }}</dd>
        </div>
        <div>
          <dt>待办</dt>
          <dd>{{ stats.data.value.backlog }}</dd>
        </div>
        <div>
          <dt>完成率</dt>
          <dd>{{ rate }}</dd>
        </div>
      </dl>
    </section>
    <section class="panel feature-stack">
      <div class="row-head">
        <h2>最近 30 天的创建与完成趋势</h2>
        <div class="actions" role="group" aria-label="统计周期">
          <button
            v-for="p in periods"
            :key="p.id"
            class="button"
            :class="{ primary: p.id === period }"
            :aria-pressed="p.id === period"
            @click="setPeriod(p.id)"
          >
            {{ p.name }}
          </button>
        </div>
      </div>
      <template v-if="!stats.error.value && !stats.loading.value && stats.data.value">
        <p class="meta">
          {{ stats.data.value.since.slice(0, 10) }} 至 {{ stats.data.value.until.slice(0, 10) }} ·
          UTC
        </p>
        <p v-if="!trend.length" class="empty">此期间暂无任务创建或完成记录。</p>
        <template v-else>
          <div class="legend">
            <span class="created">创建</span>
            <span class="done">完成</span>
          </div>
          <div
            class="chart"
            role="region"
            aria-label="趋势图，可横向滚动，下方有数据表"
            tabindex="0"
          >
            <div
              v-for="b in trend"
              :key="b.day"
              class="group"
              :title="b.day + ' · 创建 ' + b.created + ' / 完成 ' + b.done"
            >
              <div class="bars">
                <i class="created" :style="{ height: (b.created / peak) * 100 + '%' }" />
                <i class="done" :style="{ height: (b.done / peak) * 100 + '%' }" />
              </div>
              <small>{{ period === 'month' ? b.day : b.day.slice(5) }}</small>
            </div>
          </div>
          <details>
            <summary>查看趋势数据</summary>
            <table>
              <thead>
                <tr>
                  <th>周期起始</th>
                  <th>创建</th>
                  <th>完成</th>
                </tr>
              </thead>
              <tbody>
                <tr v-for="b in trend" :key="b.day">
                  <th scope="row">{{ b.day }}</th>
                  <td>{{ b.created }}</td>
                  <td>{{ b.done }}</td>
                </tr>
              </tbody>
            </table>
          </details>
        </template>
      </template>
    </section>
  </div>
</template>
<style scoped src="./metrics.css"></style>
<style scoped>
.legend,
.chart,
.bars {
  display: flex;
  gap: 0.5rem;
}
.legend {
  gap: 1rem;
  font-size: 0.8rem;
  color: var(--muted);
}
.legend span::before {
  content: '';
  display: inline-block;
  width: 0.65rem;
  height: 0.65rem;
  border-radius: 2px;
  margin-right: 0.25rem;
}
.legend .created::before,
.bars .created {
  background: var(--accent);
}
.legend .done::before,
.bars .done {
  background: #a76c22;
}
.chart {
  width: 100%;
  min-width: 0;
  align-items: end;
  overflow-x: auto;
  padding: 0.5rem 0;
}
.group {
  min-width: 3rem;
  flex: 1;
  display: grid;
  justify-items: center;
  gap: 0.4rem;
}
.bars {
  height: 9rem;
  align-items: end;
  gap: 3px;
}
.bars i {
  width: 0.6rem;
  border-radius: 3px 3px 0 0;
}
.group small {
  font-size: 0.7rem;
  color: var(--muted);
}
table {
  width: 100%;
  border-collapse: collapse;
  font-size: 0.86rem;
}
th,
td {
  text-align: left;
  padding: 0.4rem;
  border-bottom: 1px solid var(--border);
}
summary {
  cursor: pointer;
  color: var(--accent);
  margin: 0.4rem 0;
}
</style>
