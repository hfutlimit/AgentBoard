<script setup lang="ts">
import { computed, nextTick, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { Plus, RefreshCw } from 'lucide-vue-next'
import { api } from '../api'
import OverviewPanel from './OverviewPanel.vue'
import ProjectList from './ProjectList.vue'
import WorkIndex from './WorkIndex.vue'
import WorkQueue from './WorkQueue.vue'
import type { Overview } from './types'

const route = useRoute(),
  router = useRouter()
const overview = ref<Overview>(),
  revision = ref(0),
  overviewRevision = ref(0),
  error = ref(''),
  actionError = ref(''),
  pending = ref(false)
const name = ref(''),
  key = ref(''),
  description = ref(''),
  form = ref<HTMLDialogElement>()
const titles: Record<string, string> = {
  '/': '我的工作台',
  '/projects': '项目中心',
  '/epics': 'Epic 概览',
  '/stories': '故事概览',
  '/tasks': '任务概览',
  '/bugs': '缺陷概览',
  '/dashboard': '交付概览'
}
type Kind = 'epics' | 'stories' | 'tasks' | 'bugs'
const indexes: Record<string, Kind | undefined> = {
  '/epics': 'epics',
  '/stories': 'stories',
  '/tasks': 'tasks',
  '/bugs': 'bugs'
}
const workKind = computed(() => indexes[route.path])
const title = computed(() => titles[route.path] || '工作概览')
watch(
  [() => route.path, revision, overviewRevision],
  async (_, __, cleanup) => {
    error.value = ''
    if (route.path !== '/') overview.value = undefined
    if (route.path === '/projects' || workKind.value) return
    const ctl = new AbortController()
    cleanup(() => ctl.abort())
    try {
      overview.value = await api<Overview>('/api/overview', { signal: ctl.signal })
    } catch (e) {
      if (!ctl.signal.aborted) error.value = (e as Error).message
    }
  },
  { immediate: true }
)
function open() {
  actionError.value = ''
  form.value?.showModal()
}
watch(
  () => [route.path, route.query.create, form.value] as const,
  async ([path, createRequested, dialog]) => {
    if (path !== '/projects' || createRequested !== '1' || !dialog) return
    await nextTick()
    if (!dialog.open) open()
    const { create, ...query } = route.query
    await router.replace({ path, query })
  },
  { immediate: true }
)
async function create() {
  if (pending.value) return
  pending.value = true
  actionError.value = ''
  try {
    const p = await api<{ id: number }>('/api/projects', {
      method: 'POST',
      body: JSON.stringify({
        name: name.value.trim(),
        key: key.value.trim() || null,
        description: description.value.trim()
      })
    })
    form.value?.close()
    name.value = ''
    key.value = ''
    description.value = ''
    await router.push('/project/' + p.id + '/overview')
  } catch (e) {
    actionError.value = (e as Error).message
  } finally {
    pending.value = false
  }
}
</script>
<template>
  <div class="page home">
    <div class="page-heading">
      <div>
        <h1>{{ title }}</h1>
        <p>
          {{
            route.path === '/projects'
              ? '管理项目、成员与交付进展。'
              : workKind
                ? '浏览有权访问的项目，按标题和状态定位工作项。'
                : route.path === '/'
                  ? '从待办工作、近期文档或收藏项目继续。'
                  : '查看交付进度与近七天的活动。'
          }}
        </p>
      </div>
      <div class="actions">
        <button class="icon" aria-label="刷新工作概览" @click="revision++">
          <RefreshCw :size="17" />
        </button>
        <button class="primary" @click="open">
          <Plus :size="17" />
          新建项目
        </button>
      </div>
    </div>
    <WorkIndex v-if="workKind" :kind="workKind" :revision="revision" />
    <template v-else-if="route.path !== '/projects'">
      <p v-if="error" class="error" role="alert">
        {{ error }}
        <button @click="revision++">重新加载</button>
      </p>
      <p v-else-if="!overview" role="status">正在读取工作概览…</p>
      <OverviewPanel :data="overview">
        <template v-if="route.path === '/'" #default><WorkQueue :key="revision" @changed="overviewRevision++" /></template>
      </OverviewPanel>
    </template>
    <ProjectList v-if="!workKind" :revision="revision" />
    <dialog
      ref="form"
      aria-labelledby="create-project-title"
      @cancel="pending && $event.preventDefault()"
    >
      <form @submit.prevent="create">
        <h2 id="create-project-title">新建项目</h2>
        <label>
          项目名称
          <input v-model="name" required maxlength="200" autofocus />
        </label>
        <label>
          项目代号（可选）
          <input v-model="key" maxlength="20" placeholder="例如 ATLAS" />
        </label>
        <label>
          项目描述（可选）
          <textarea v-model="description" rows="3" />
        </label>
        <p v-if="actionError" class="error" role="alert">{{ actionError }}</p>
        <div class="actions">
          <button type="button" :disabled="pending" @click="form?.close()">取消</button>
          <button class="primary" :disabled="pending || !name.trim()">
            {{ pending ? '创建中…' : '创建项目' }}
          </button>
        </div>
      </form>
    </dialog>
  </div>
</template>
