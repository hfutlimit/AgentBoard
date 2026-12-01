<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { Files, Folder, FolderOpen, ChevronRight, ChevronDown, Inbox } from 'lucide-vue-next'
import { flattenFolders } from './folders'
import type { Folder as FolderRow } from './support'

const props = defineProps<{ folders: FolderRow[]; selected: string; dragging: boolean }>()
const emit = defineEmits<{
  select: [folder: string]
  dragFolder: [event: DragEvent, id: number]
  dropOn: [id: number | null]
  dragEnd: []
}>()
const folded = ref<number[]>([]),
  root = ref(0),
  target = ref<string>()
const all = computed(() => flattenFolders(props.folders))
const scoped = computed(() =>
  root.value
    ? all.value.filter((f) => f.id === root.value || f.parents.includes(root.value))
    : all.value
)
const lines = computed(() => {
  const ids = new Set(scoped.value.map((f) => f.id))
  const hidden = new Set(folded.value.filter((id) => ids.has(id)))
  return scoped.value.filter((f) => !f.parents.some((parent) => hidden.has(parent)))
})
const current = computed(() => all.value.find((f) => String(f.id) === props.selected))
function toggle(id: number) {
  folded.value = folded.value.includes(id)
    ? folded.value.filter((n) => n !== id)
    : [...folded.value, id]
}
watch(
  () => props.folders,
  () => {
    if (root.value && !all.value.some((f) => f.id === root.value)) root.value = 0
  }
)
watch(
  () => props.dragging,
  (isDragging) => {
    if (!isDragging) target.value = undefined
  }
)
function over(event: DragEvent, id: number | null) {
  if (!props.dragging) return
  event.preventDefault()
  if (event.dataTransfer) event.dataTransfer.dropEffect = 'move'
  target.value = String(id)
}
function drop(event: DragEvent, id: number | null) {
  if (!props.dragging) return
  event.preventDefault()
  target.value = undefined
  emit('dropOn', id)
}
</script>
<template>
  <nav class="folder-tree" aria-label="文档文件夹">
    <h2>文件夹</h2>
    <button :class="{ current: selected === '' }" @click="emit('select', '')">
      <Files :size="16" />
      全部文档
    </button>
    <button
      :class="{ current: selected === 'root', destination: target === 'null' }"
      @click="emit('select', 'root')"
      @dragover="over($event, null)"
      @dragleave="target = undefined"
      @drop="drop($event, null)"
    >
      <Inbox :size="16" />
      根目录文档
    </button>
    <button v-if="root" class="focus-control" @click="root = 0">返回完整文件夹树</button>
    <div
      class="node"
      v-for="f in lines"
      :key="f.id"
      :class="{ destination: target === String(f.id) }"
      :style="{
        '--depth': Math.min(5, Math.max(0, f.depth - (root ? (scoped[0]?.depth ?? 0) : 0)))
      }"
      @dragover="over($event, f.id)"
      @dragleave="target = undefined"
      @drop="drop($event, f.id)"
    >
      <button
        v-if="f.hasChildren"
        class="twist"
        :aria-expanded="!folded.includes(f.id)"
        :aria-label="(folded.includes(f.id) ? '展开' : '收起') + f.name"
        @click="toggle(f.id)"
      >
        <component :is="folded.includes(f.id) ? ChevronRight : ChevronDown" :size="14" />
      </button>
      <button
        :class="{ current: selected === String(f.id) }"
        :title="f.path"
        draggable="true"
        @dragstart="emit('dragFolder', $event, f.id)"
        @dragend="emit('dragEnd')"
        @click="emit('select', String(f.id))"
      >
        <component :is="selected === String(f.id) ? FolderOpen : Folder" :size="16" />
        <span>{{ f.name }}</span>
      </button>
    </div>
    <button
      v-if="current && current.hasChildren && current.id !== root"
      class="focus-control"
      @click="
        () => {
          if (!current) return
          root = current.id
          folded = folded.filter((id) => id !== root)
        }
      "
    >
      聚焦当前文件夹
    </button>
  </nav>
</template>
<style scoped>
.folder-tree {
  display: grid;
  gap: 3px;
  align-content: start;
  min-width: 0;
}
.folder-tree h2 {
  margin: 0 0 0.7rem;
}
.folder-tree button {
  display: flex;
  align-items: center;
  gap: 0.5rem;
  border: none;
  background: transparent;
  color: var(--text);
  text-align: left;
  padding: 0.52rem 0.54rem;
  border-radius: 0.4rem;
  font: inherit;
  font-size: 0.86rem;
  cursor: pointer;
  line-height: 1.45;
}
.folder-tree button svg {
  flex-shrink: 0;
}
.folder-tree button:hover,
.folder-tree button.current {
  background: var(--bg);
  color: var(--accent);
}
.node {
  padding-inline-start: calc(var(--depth) * 0.65rem);
  display: flex;
  align-items: center;
}
.node button:not(.twist) {
  flex: 1;
  min-width: 0;
}
.node button span {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.folder-tree button.twist {
  padding: 0.3rem 0.1rem;
}
.folder-tree .destination {
  outline: 2px dashed var(--accent);
  border-radius: 0.4rem;
}
.folder-tree button.focus-control {
  font-size: 0.77rem;
  color: var(--accent);
}
</style>
