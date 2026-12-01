<script setup lang="ts">
import { computed } from 'vue'
import { useRoute } from 'vue-router'
import LibraryIndex from './LibraryIndex.vue'
import DocumentDetail from './DocumentDetail.vue'
import ProposalDetail from './ProposalDetail.vue'
import AgentDirectory from './AgentDirectory.vue'
import NotificationsView from './NotificationsView.vue'
import AccountSettings from './AccountSettings.vue'
import AdminView from './AdminView.vue'

const route = useRoute()
const parts = computed(() => route.path.split('/').filter(Boolean))
const project = computed(() => (parts.value[0] === 'project' ? Number(parts.value[1]) : undefined))
const feature = computed(() => parts.value[project.value ? 2 : 0])
const id = computed(() => Number(parts.value[project.value ? 3 : 1]) || undefined)
const base = computed(
  () => (project.value ? '/project/' + project.value : '') + '/' + feature.value
)
</script>
<template>
  <section class="feature-space">
    <RouterLink v-if="project" class="feature-back" :to="'/project/' + project + '/overview'">
      ← 项目工作区
    </RouterLink>
    <template v-if="feature === 'documents' || feature === 'proposals'">
      <LibraryIndex v-if="!id" :key="base" :kind="feature" :project="project" :base="base" />
      <DocumentDetail
        v-else-if="feature === 'documents'"
        :key="base + id"
        :id="id"
        :project="project"
        :base="base"
      />
      <ProposalDetail v-else :key="base + id" :id="id" :project="project" :base="base" />
    </template>
    <AgentDirectory v-else-if="feature === 'agents'" />
    <NotificationsView v-else-if="feature === 'notifications'" />
    <AccountSettings v-else-if="feature === 'settings'" />
    <AdminView v-else-if="feature === 'admin'" :section="parts[1]" />
  </section>
</template>
<style src="./features.css"></style>
