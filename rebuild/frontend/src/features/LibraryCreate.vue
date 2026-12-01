<script setup lang="ts">
import { computed, ref } from 'vue'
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
    const item = await write<LibraryItem>('/api/' + props.kind, 'POST', payload)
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
    <div class="actions">
      <button class="button primary" :disabled="!projectId || !title || act.pending.value">
        创建{{ noun }}
      </button>
      <button type="button" class="button" @click="emit('close')">取消</button>
    </div>
    <p v-if="act.error.value" class="error" role="alert">{{ act.error.value }}</p>
  </form>
</template>
