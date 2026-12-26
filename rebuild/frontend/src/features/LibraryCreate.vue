<script setup lang="ts">
import { useCreationDraft } from '../shared/useCreationDraft'
import { profile, QueuedWrite } from '../api'
import { computed, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { documentTypes, label, useAction, write } from './support'
import type { LibraryItem, ProjectChoice } from './support'

const props = defineProps<{
  kind: 'documents' | 'proposals'
  base: string
  project?: number
  selectedProject?: number
  folder?: number
  projects: ProjectChoice[]
}>()
const emit = defineEmits<{ close: [] }>()
const router = useRouter(),
  route = useRoute()
const projectId = ref(props.project || props.selectedProject || 0),
  title = ref(''),
  content = ref(''),
  newType = ref('plan')
const docs = computed(() => props.kind === 'documents'),
  noun = computed(() => (docs.value ? '文档' : '提案'))
const act = useAction()
const lastKey = 'ab:last-new:' + profile.value!.id + ':' + props.kind
if (!projectId.value) {
  try {
    projectId.value = Number(localStorage.getItem(lastKey)) || 0
  } catch {
    /* optional */
  }
}
watch(projectId, (id) => {
  if (!props.project && !props.selectedProject) {
    try {
      localStorage.setItem(lastKey, String(id))
    } catch {
      /* optional */
    }
  }
})
const { notice, failed, discard, finish } = useCreationDraft(
  () => props.kind + ':' + projectId.value,
  { title, content, newType }
)
function close() {
  if (!failed.value || confirm('草稿无法保存，仍然离开？')) emit('close')
}
async function create() {
  await act.run(async () => {
    const payload = {
      project_id: projectId.value,
      title: title.value.trim(),
      content: content.value,
      ...(docs.value
        ? {
            type: newType.value,
            folder_id: projectId.value === props.selectedProject ? props.folder : undefined
          }
        : {})
    }
    let item: LibraryItem
    try {
      item = await write<LibraryItem>('/api/' + props.kind, 'POST', payload)
    } catch (error) {
      if (!(error instanceof QueuedWrite)) throw error
      finish()
      emit('close')
      return
    }
    finish()
    await router.push({ path: props.base + '/' + item.id, query: route.query })
  })
}
</script>
<template>
  <form class="panel feature-stack formbox" @submit.prevent="create">
    <label class="field">
      所属项目
      <select v-model.number="projectId" required :disabled="!!project">
        <option disabled :value="0">选择项目</option>
        <option v-for="p in projects" :key="p.id" :value="p.id">{{ p.name }}</option>
      </select>
    </label>
    <label class="field">
      标题
      <input v-model.trim="title" required maxlength="300" autofocus />
    </label>
    <label v-if="docs" class="field">
      文档类型
      <select v-model="newType">
        <option v-for="t in documentTypes" :key="t" :value="t">{{ label(t) }}</option>
      </select>
    </label>
    <label class="field">
      {{ docs ? '正文' : '需求描述' }}
      <textarea v-model="content" rows="6" />
    </label>
    <div v-if="notice" class="actions">
      <small :class="failed ? 'error' : 'meta'">{{ notice }}</small>
      <button type="button" :disabled="act.pending.value" @click="discard">丢弃草稿</button>
    </div>
    <div class="actions">
      <button class="button primary" :disabled="!projectId || !title || act.pending.value">
        创建{{ noun }}
      </button>
      <button type="button" class="button" :disabled="act.pending.value" @click="close">
        暂时关闭
      </button>
    </div>
    <p v-if="act.error.value" class="error" role="alert">{{ act.error.value }}</p>
  </form>
</template>
