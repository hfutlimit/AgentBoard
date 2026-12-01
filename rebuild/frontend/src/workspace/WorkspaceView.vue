<script setup lang="ts">
import { computed } from 'vue'
import { useRoute, RouterLink } from 'vue-router'
import { api } from '../api'
import { useResource, names, type Kind, type Project, type WorkItem } from './board'
import EntityDetail from './EntityDetail.vue'
import ProjectBoard from './ProjectBoard.vue'
import ProjectSettings from './ProjectSettings.vue'
import WorkspaceContexts from './WorkspaceContexts.vue'
const route = useRoute()
const sections = {
  overview: '概览',
  kanban: '看板',
  epics: 'Epics',
  backlog: '工作项',
  sprints: '迭代',
  proposals: '提案',
  documents: '文档',
  members: '成员',
  settings: '设置'
}
const legacyKinds: Record<string, Kind> = {
  epic: 'epics',
  story: 'stories',
  task: 'tasks',
  sprint: 'sprints'
}
const legacyKind = computed(() => legacyKinds[route.path.split('/')[1]])
const section = computed(() => String(route.params.section || legacyKind.value || 'overview'))
const kind = computed(() =>
  Object.hasOwn(names, section.value) ? (section.value as Kind) : undefined
)
const eid = computed(() => Number(legacyKind.value ? route.params.id : route.params.entityId) || 0)
const {
  data: context,
  error,
  loading,
  reload
} = useResource(
  () => route.path,
  async (signal) => {
    let pid = Number(route.params.id)
    let item: WorkItem | undefined, parentEpic: WorkItem | undefined
    if (eid.value) {
      if (!kind.value) throw new Error('此详情页不存在。')
      item = await api<WorkItem>(`/api/${kind.value}/${eid.value}`, { signal })
      let actualProject = item.project_id
      if (kind.value === 'stories' && item.epic_id) {
        parentEpic = await api<WorkItem>(`/api/epics/${item.epic_id}`, { signal })
        actualProject = parentEpic.project_id
      }
      if (legacyKind.value) pid = actualProject || 0
      else if (actualProject !== pid) throw new Error('此工作项不属于当前项目。')
    }
    if (!Number.isSafeInteger(pid) || pid <= 0) throw new Error('无效的项目编号。')
    const project = await api<Project>(`/api/projects/${pid}`, { signal })
    return { project, item, parentEpic }
  }
)
const activeNav = computed(
  () => ({ stories: 'epics', tasks: 'backlog' })[section.value] || section.value
)
</script>
<template>
  <div class="ws">
    <div v-if="error" class="error" role="alert">
      {{ error }}
      <button @click="reload">重试</button>
      <RouterLink to="/projects">返回项目</RouterLink>
    </div>
    <p v-else-if="loading" class="empty" role="status">正在打开工作区…</p>
    <template v-else-if="context">
      <div class="head">
        <nav class="crumb" aria-label="面包屑">
          <RouterLink to="/projects">项目</RouterLink>
          <span>/</span>
          <RouterLink :to="`/project/${context.project.id}/overview`">
            {{ context.project.name }}
          </RouterLink>
          <template v-if="context.item">
            <span>/</span>
            <span>{{ kind && names[kind] }} #{{ eid }}</span>
          </template>
        </nav>
        <WorkspaceContexts :project="context.project.id" :kind="kind" :item="context.item" />
      </div>
      <div class="project-heading">
        <span class="project-sign" aria-hidden="true">
          {{ (context.project.key || context.project.name).slice(0, 2).toUpperCase() }}
        </span>
        <div>
          <h1>{{ context.project.name }}</h1>
          <p v-if="context.project.description">{{ context.project.description }}</p>
        </div>
        <span v-if="context.project.is_archived" class="status">已归档</span>
      </div>
      <nav class="section-nav" aria-label="项目导航">
        <RouterLink
          v-for="(title, key) in sections"
          :key="key"
          :to="`/project/${context.project.id}/${key}`"
          :aria-current="activeNav === key ? 'page' : undefined"
          :class="{ selected: activeNav === key }"
        >
          {{ title }}
        </RouterLink>
      </nav>
      <EntityDetail
        v-if="context.item && kind"
        :key="route.path"
        :project="context.project.id"
        :kind="kind"
        :initial="context.item"
        :epic="context.parentEpic"
      />
      <ProjectSettings
        v-else-if="['settings', 'members'].includes(section)"
        :key="route.path"
        :project="context.project"
        :section="section"
        @changed="reload"
      />
      <ProjectBoard
        v-else-if="['overview', 'epics', 'kanban', 'backlog', 'sprints'].includes(section)"
        :key="route.path"
        :project="context.project"
        :section="section"
      />
      <p v-else class="empty" role="alert">
        此项目页面不存在。
        <RouterLink :to="`/project/${context.project.id}/overview`">返回项目概览</RouterLink>
      </p>
    </template>
  </div>
</template>
<style src="./workspace.css"></style>
