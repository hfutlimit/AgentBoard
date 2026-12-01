<script setup lang="ts">
import { computed, ref } from 'vue'
import { api } from '../api'
import { displayError, useResource, write, type WorkItem } from './board'
import TaskPicker from './TaskPicker.vue'
const props = defineProps<{
  sprint: WorkItem
  project: number
  tasks: WorkItem[]
  revision: number
}>()
const emit = defineEmits<{ changed: [] }>()
interface Burn {
  total_tasks: number
  done_tasks: number
  remaining_tasks: number
  days: { date: string; ideal_remaining: number; actual_remaining: number }[]
}
const days = ref(14),
  edit = ref(false),
  pick = ref<WorkItem | null>(null),
  busy = ref(false),
  error = ref(''),
  message = ref('')
const {
  data,
  loading,
  error: loadError,
  reload
} = useResource(
  () => [props.sprint.id, props.sprint.status, props.revision, days.value].join(':'),
  (signal) => api<Burn>(`/api/sprints/${props.sprint.id}/burndown?days=${days.value}`, { signal })
)
const max = computed(() =>
  Math.max(1, ...(data.value?.days || []).flatMap((d) => [d.ideal_remaining, d.actual_remaining]))
)
async function add() {
  if (busy.value || !pick.value) return
  busy.value = true
  error.value = ''
  try {
    await write('/api/tasks/' + pick.value.id, 'PATCH', { sprint_id: props.sprint.id })
    message.value = '已将“' + pick.value.title + '”编入本迭代'
    pick.value = null
    edit.value = false
    emit('changed')
  } catch (e) {
    error.value = displayError(e)
  } finally {
    busy.value = false
  }
}
</script>
<template>
  <article class="panel sprint-plan">
    <div class="head">
      <h3>迭代燃尽图</h3>
      <select aria-label="燃尽图时间范围" v-model.number="days">
        <option :value="7">最近 7 天</option>
        <option :value="14">最近 14 天</option>
        <option :value="30">最近 30 天</option>
      </select>
    </div>
    <p v-if="loadError" class="error" role="alert">
      {{ loadError }}
      <button @click="reload">重试</button>
    </p>
    <small v-else-if="loading">正在加载进度…</small>
    <template v-else-if="data">
      <div class="burn-summary">
        <strong>{{ data.remaining_tasks }} 项剩余</strong>
        <span>{{ data.done_tasks }} / {{ data.total_tasks }} 已完成</span>
      </div>
      <div
        v-if="data.days.length"
        class="chart"
        role="img"
        aria-label="迭代剩余任务趋势；详细数值见下方数据表"
      >
        <div
          v-for="d in data.days"
          :key="d.date"
          :title="
            d.date.slice(0, 10) + ' · 实际 ' + d.actual_remaining + ' / 计划 ' + d.ideal_remaining
          "
        >
          <i :style="{ height: (100 * d.actual_remaining) / max + '%' }"></i>
          <b :style="{ bottom: (100 * d.ideal_remaining) / max + '%' }"></b>
        </div>
      </div>
      <div v-if="data.days.length" class="axis">
        <small>{{ data.days[0]?.date.slice(0, 10) }}</small>
        <small>柱：实际剩余　横线：计划剩余</small>
        <small>{{ data.days.at(-1)?.date.slice(0, 10) }}</small>
      </div>
      <details v-if="data.days.length">
        <summary>查看每日数据</summary>
        <table>
          <thead>
            <tr>
              <th>日期</th>
              <th>计划剩余</th>
              <th>实际剩余</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="d in data.days" :key="d.date">
              <td>{{ d.date.slice(0, 10) }}</td>
              <td>{{ d.ideal_remaining }}</td>
              <td>{{ d.actual_remaining }}</td>
            </tr>
          </tbody>
        </table>
      </details>
    </template>
    <button v-if="sprint.status !== 'completed'" :aria-expanded="edit" @click="edit = !edit">
      将已有任务编入迭代
    </button>
    <form v-if="edit" @submit.prevent="add">
      <TaskPicker
        v-model="pick"
        :project="project"
        :exclude="tasks.map((t) => t.id)"
        caption="待编入任务"
      />
      <p v-if="pick?.sprint_id && pick.sprint_id !== sprint.id">
        此任务将从迭代 #{{ pick.sprint_id }} 移至当前迭代。
      </p>
      <button class="primary" :disabled="busy || !pick || pick.sprint_id === sprint.id">
        编入迭代
      </button>
    </form>
    <p v-if="message" class="notice" role="status">{{ message }}</p>
    <p v-if="error" role="alert" class="error">{{ error }}</p>
  </article>
</template>
<style scoped>
.burn-summary,
.axis {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 0.5rem;
  flex-wrap: wrap;
}
.burn-summary span,
.axis {
  color: var(--muted);
  font-size: 0.8rem;
}
.chart {
  display: flex;
  align-items: end;
  height: 110px;
  gap: 3px;
  border-bottom: 1px solid var(--border);
}
.chart div {
  position: relative;
  flex: 1;
  height: 100%;
  background: var(--bg);
  border-radius: 0.25rem 0.25rem 0 0;
}
.chart i {
  position: absolute;
  bottom: 0;
  width: 100%;
  background: var(--accent);
  border-radius: 0.2rem 0.2rem 0 0;
  opacity: 0.72;
}
.chart b {
  position: absolute;
  width: 100%;
  border-top: 2px solid var(--text);
}
.sprint-plan table {
  width: 100%;
  text-align: left;
}
.sprint-plan th,
.sprint-plan td {
  padding: 0.25rem;
}
</style>
