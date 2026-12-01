<script setup lang="ts">
import { computed } from 'vue'
import { profile } from '../api'
import AdminDashboard from './admin/AdminDashboard.vue'
import AdminStatistics from './admin/AdminStatistics.vue'
import AdminDirectory from './admin/AdminDirectory.vue'

const props = defineProps<{ section?: string }>()
const sections = [
  { id: 'dashboard', title: '管理概览' },
  { id: 'stats', title: '任务统计' },
  { id: 'users', title: '用户管理' },
  { id: 'projects', title: '项目管理' },
  { id: 'audit', title: '审计日志' }
] as const
const current = computed(() => sections.find((s) => s.id === (props.section ?? 'dashboard')))
</script>
<template>
  <header class="feature-header">
    <h1>{{ current?.title ?? '管理后台' }}</h1>
    <RouterLink v-if="profile?.is_admin" class="button" to="/operations">运行监控 →</RouterLink>
  </header>
  <p v-if="!profile" class="empty" role="status">正在读取账户…</p>
  <p v-else-if="!profile.is_admin" class="error" role="alert">
    需要管理员权限。
    <RouterLink to="/" class="text-link">返回工作台</RouterLink>
  </p>
  <template v-else>
    <nav class="toolbar admin-nav" aria-label="后台导航">
      <RouterLink
        v-for="s in sections"
        :key="s.id"
        :to="'/admin/' + s.id"
        :aria-current="current?.id === s.id ? 'page' : undefined"
      >
        {{ s.title }}
      </RouterLink>
    </nav>
    <AdminDashboard v-if="current?.id === 'dashboard'" />
    <AdminStatistics v-else-if="current?.id === 'stats'" />
    <AdminDirectory
      v-else-if="current?.id === 'users' || current?.id === 'projects' || current?.id === 'audit'"
      :key="current.id"
      :kind="current.id"
    />
    <p v-else class="empty">此后台页面不存在。</p>
  </template>
</template>
<style scoped>
.admin-nav {
  gap: 0.35rem;
  margin: 0 0 1.2rem;
  border-bottom: 1px solid var(--border);
  padding-bottom: 0.5rem;
}
.admin-nav a {
  padding: 0.4rem 0.64rem;
  color: var(--muted);
  text-decoration: none;
  border-radius: 0.4rem;
  font-weight: 600;
  font-size: 0.9rem;
}
.admin-nav a:hover,
.admin-nav a[aria-current='page'] {
  color: var(--accent);
  background: var(--bg);
}
</style>
