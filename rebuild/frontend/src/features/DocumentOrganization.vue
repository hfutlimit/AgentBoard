<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { flattenFolders } from './folders'
import {
  allOptions,
  documentTypes,
  label,
  list,
  query,
  useAction,
  useResource,
  write
} from './support'
import type { Folder, LibraryItem } from './support'
type Named = { id: number; title: string }
const props = defineProps<{ doc: LibraryItem }>()
const emit = defineEmits<{ changed: [] }>()
const form = ref(false),
  folder = ref(0),
  epic = ref(0),
  story = ref(0),
  kind = ref('plan')
const folders = useResource((signal) =>
  list<Folder>(query('/api/document-folders', { project_id: props.doc.project_id }), signal)
)
const epics = useResource((signal) =>
  allOptions<Named>('/api/projects/' + props.doc.project_id + '/epics', signal)
)
const stories = useResource((signal) =>
  epic.value
    ? allOptions<Named>('/api/epics/' + epic.value + '/stories', signal)
    : Promise.resolve([])
)
const lines = computed(() => flattenFolders(folders.data.value ?? [])),
  act = useAction()
function open(detail: Event) {
  form.value = (detail.target as HTMLDetailsElement).open
  if (!form.value) return
  folder.value = props.doc.folder_id ?? 0
  epic.value = props.doc.epic_id ?? 0
  story.value = props.doc.story_id ?? 0
  kind.value = props.doc.type ?? 'plan'
  void folders.load()
  void epics.load()
  void stories.load()
}
watch(epic, () => void stories.load())
function save() {
  void act.run(async () => {
    await write('/api/documents/' + props.doc.id, 'PATCH', {
      folder_id: folder.value || null,
      epic_id: epic.value || null,
      story_id: story.value || null,
      type: kind.value
    })
    emit('changed')
  }, '已保存文档归档信息')
}
</script>
<template>
  <details class="organize" @toggle="open">
    <summary>归档与关联</summary>
    <form v-if="form" class="feature-stack" @submit.prevent="save">
      <div class="columns">
        <label class="field">
          所在文件夹
          <select v-model.number="folder">
            <option :value="0">根目录</option>
            <option v-for="f in lines" :value="f.id" :key="f.id">{{ f.path }}</option>
          </select>
        </label>
        <label class="field">
          文档类型
          <select v-model="kind">
            <option v-for="t in documentTypes" :key="t" :value="t">{{ label(t) }}</option>
          </select>
        </label>
        <label class="field">
          关联 Epic
          <select v-model.number="epic" @change="story = 0">
            <option :value="0">无关联</option>
            <option v-for="e in epics.data.value" :value="e.id" :key="e.id">{{ e.title }}</option>
          </select>
        </label>
        <label class="field">
          关联 Story
          <select v-model.number="story" :disabled="!epic">
            <option :value="0">无关联</option>
            <option v-for="s in stories.data.value" :value="s.id" :key="s.id">{{ s.title }}</option>
          </select>
        </label>
      </div>
      <p
        v-if="act.error.value || folders.error.value || epics.error.value || stories.error.value"
        class="error"
      >
        {{ act.error.value || folders.error.value || epics.error.value || stories.error.value }}
      </p>
      <div class="actions">
        <button class="button" :disabled="act.pending.value">保存归档信息</button>
        <span role="status" class="feedback">{{ act.feedback.value }}</span>
      </div>
    </form>
  </details>
</template>
<style scoped>
.organize {
  border-top: 1px solid var(--border);
  padding-top: 1rem;
}
.organize summary {
  cursor: pointer;
  font-size: 0.9rem;
  font-weight: 650;
}
.organize form {
  margin-top: 1rem;
}
</style>
