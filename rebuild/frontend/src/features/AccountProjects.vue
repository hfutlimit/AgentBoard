<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { api } from '../api'
import { query, useResource } from './support'
interface Membership {
  id: number
  name: string
  key?: string
  membership_role?: string
}
const page = ref(0),
  size = 20
const path = computed(() =>
  query('/api/projects/center', { scope: 'mine', limit: size, offset: page.value * size })
)
const projects = useResource((signal) =>
  api<{ items: Membership[]; total: number }>(path.value, { signal })
)
watch(path, () => void projects.load(), { immediate: true })
</script>
<template>
  <section class="panel feature-stack">
    <div class="row-head">
      <h2>我的项目</h2>
      <RouterLink class="button" :to="{ path: '/projects', query: { create: '1' } }">
        新建项目
      </RouterLink>
    </div>
    <p v-if="projects.loading.value" class="meta" role="status">正在加载项目…</p>
    <p v-else-if="projects.error.value" class="error" role="alert">
      {{ projects.error.value }}
      <button class="button" @click="projects.load">重试</button>
    </p>
    <template v-else>
      <p v-if="!projects.data.value?.items.length" class="empty">你还没有创建或加入项目。</p>
      <article v-for="p in projects.data.value?.items" :key="p.id" class="entry">
        <div class="row-head">
          <RouterLink class="text-link" :to="'/project/' + p.id + '/overview'">
            {{ p.name }}
          </RouterLink>
          <span class="pill">{{ p.membership_role === 'owner' ? '负责人' : '成员' }}</span>
        </div>
        <div class="row-head">
          <span class="meta">{{ p.key || '项目 #' + p.id }}</span>
          <RouterLink class="button" :to="'/project/' + p.id + '/settings'">项目设置</RouterLink>
        </div>
      </article>
    </template>
    <div v-if="page || (projects.data.value?.total ?? 0) > size" class="actions pagination">
      <button class="button" :disabled="!page" @click="page--">上一页</button>
      <span>第 {{ page + 1 }} 页</span>
      <button
        class="button"
        :disabled="(page + 1) * size >= (projects.data.value?.total ?? 0)"
        @click="page++"
      >
        下一页
      </button>
    </div>
  </section>
</template>
