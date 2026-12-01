<script setup lang="ts">
import { computed } from 'vue'
import { ArrowUpRight, FolderKanban, Layers, ListChecks, CircleCheck } from 'lucide-vue-next'
import { statusNames, type Overview } from './types'
const props = defineProps<{ data?: Overview }>()
const cards = computed(() => [
  { label: '可见项目', value: props.data?.counts.projects, icon: FolderKanban, to: '/projects' },
  { label: '用户故事', value: props.data?.counts.stories, icon: Layers, to: '/stories' },
  { label: '工作任务', value: props.data?.counts.tasks, icon: ListChecks, to: '/tasks' },
  {
    label: '已完成任务',
    value: props.data?.counts.done_tasks,
    icon: CircleCheck,
    to: '/tasks?status=done'
  }
])
const max = computed(() => Math.max(1, ...(props.data?.activity_7d ?? []).map((b) => b.count)))
</script>
<template>
  <div class="stat-grid">
    <RouterLink class="stat-card" v-for="(item, i) in cards" :to="item.to" :key="item.label">
      <div>
        <span>{{ item.label }}</span>
        <strong>{{ item.value?.toLocaleString() ?? '—' }}</strong>
      </div>
      <span class="stat-icon" :class="'tone-' + i"><component :is="item.icon" :size="21" /></span>
    </RouterLink>
  </div>
  <div class="workbench-body">
    <div class="inbox-slot" v-if="$slots.default"><slot /></div>
    <div v-if="data" class="insights">
      <section class="panel">
        <h2>近七天动态</h2>
        <div class="bars" v-if="data.activity_7d.length">
          <div v-for="d in data.activity_7d" :key="d.day" :title="d.day + ' · ' + d.count">
            <strong>{{ d.count }}</strong>
            <span :style="{ height: 3 + (45 * d.count) / max + 'px' }"></span>
            <small>{{ d.day.slice(-5) }}</small>
          </div>
        </div>
        <p v-else class="muted">暂无动态记录</p>
      </section>
      <section class="panel">
        <h2>任务状态</h2>
        <div v-if="data.status_distribution.length && data.counts.tasks" class="distribution">
          <div class="stack">
            <i
              v-for="(s, i) in data.status_distribution"
              :key="s.status"
              :class="'seg-' + (i % 5)"
              :style="{ flex: s.count }"
            ></i>
          </div>
          <div class="legend">
            <RouterLink
              v-for="(s, i) in data.status_distribution"
              :key="s.status"
              :to="{ path: '/tasks', query: { status: s.status } }"
              :aria-label="(statusNames[s.status] || s.status) + ' ' + s.count + ' 个任务'"
            >
              <i :class="'seg-' + (i % 5)"></i>
              {{ statusNames[s.status] || s.status }}
              <b>{{ s.count }}</b>
              <ArrowUpRight :size="11" />
            </RouterLink>
          </div>
        </div>
        <p v-else class="muted">创建任务后可查看状态分布。</p>
      </section>
    </div>
  </div>
</template>
<style scoped>
.workbench-body:has(.inbox-slot) {
  display: grid;
  grid-template-columns: minmax(0, 1.55fr) minmax(245px, 1fr);
  gap: 16px;
  align-items: start;
}
.workbench-body:has(.inbox-slot) .insights {
  grid-template-columns: 1fr;
  gap: 12px;
}
.insights .panel {
  min-height: 0;
}
.legend a {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  font-size: 0.84rem;
}
.legend a:hover {
  text-decoration: underline;
}
@media (max-width: 1080px) {
  .workbench-body:has(.inbox-slot) {
    grid-template-columns: 1fr;
  }
  .workbench-body:has(.inbox-slot) .insights {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
}
@media (max-width: 680px) {
  .workbench-body:has(.inbox-slot) .insights {
    grid-template-columns: 1fr;
  }
}
</style>
