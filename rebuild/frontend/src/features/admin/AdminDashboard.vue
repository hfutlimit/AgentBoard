<script setup lang="ts">
import { onMounted } from 'vue'
import { api, profile } from '../../api'
import { useResource } from '../support'
interface Overview {
  users: number
  administrators: number
  projects: number
  archived_projects: number
}
interface Telemetry {
  mean_ms: number
  p95_ms: number
  requests: number
  errors: number
}
const overview = useResource((signal) =>
  api<Overview>('/api/admin/reporting/dashboard', { signal })
)
const telemetry = useResource((signal) => api<Telemetry>('/api/admin/telemetry', { signal }))
function refresh() {
  void overview.load()
  void telemetry.load()
}
onMounted(refresh)
</script>
<template>
  <div class="feature-stack">
    <section class="panel feature-stack">
      <div class="row-head">
        <h2>工作区概况</h2>
        <button
          class="button"
          :disabled="overview.loading.value || telemetry.loading.value"
          @click="refresh"
        >
          刷新
        </button>
      </div>
      <p class="meta">当前管理员 · {{ profile?.display_name || profile?.username }}</p>
      <p v-if="overview.error.value" class="error" role="alert">{{ overview.error.value }}</p>
      <p v-else-if="!overview.data.value" class="meta" role="status">正在加载工作区数据…</p>
      <div v-else class="totals">
        <RouterLink to="/admin/users">
          <small>注册用户</small>
          <strong>{{ overview.data.value.users }}</strong>
          <span>管理员 {{ overview.data.value.administrators }} 人</span>
        </RouterLink>
        <RouterLink to="/admin/projects">
          <small>项目</small>
          <strong>{{ overview.data.value.projects }}</strong>
          <span>已归档 {{ overview.data.value.archived_projects }} 个</span>
        </RouterLink>
      </div>
    </section>
    <section class="panel feature-stack">
      <div class="row-head">
        <h2>API 运行情况</h2>
        <RouterLink class="text-link" to="/operations">查看监控</RouterLink>
      </div>
      <p v-if="telemetry.error.value" class="error" role="alert">{{ telemetry.error.value }}</p>
      <p v-else-if="!telemetry.data.value" role="status" class="meta">正在读取指标…</p>
      <dl v-else class="totals">
        <div>
          <dt>本次启动累计请求</dt>
          <dd>{{ telemetry.data.value.requests }}</dd>
        </div>
        <div>
          <dt>服务器错误（5xx）</dt>
          <dd>{{ telemetry.data.value.errors }}</dd>
        </div>
        <div>
          <dt>平均响应</dt>
          <dd>{{ telemetry.data.value.mean_ms }} ms</dd>
        </div>
        <div>
          <dt>P95 响应</dt>
          <dd>{{ telemetry.data.value.p95_ms }} ms</dd>
        </div>
      </dl>
    </section>
  </div>
</template>
<style scoped src="./metrics.css"></style>
