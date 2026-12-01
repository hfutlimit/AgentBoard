<script setup lang="ts">
import { computed, ref } from 'vue'
import { flattenFolders } from './folders'
import { useAction, write } from './support'
import type { Folder } from './support'
const props = defineProps<{ project: number; folders: Folder[] }>()
const emit = defineEmits<{ change: [] }>()
const selected = ref(0),
  name = ref(''),
  parent = ref(0)
const tree = computed(() => flattenFolders(props.folders))
const destinations = computed(() =>
  tree.value.filter((f) => f.id !== selected.value && !f.parents.includes(selected.value))
)
const act = useAction()
function choose() {
  const folder = props.folders.find((f) => f.id === selected.value)
  name.value = folder?.name ?? ''
  parent.value = folder?.parent_id ?? 0
}
function submit(remove = false) {
  if (remove && !confirm('删除此文件夹？子文档和子文件夹将移至上一级。')) return
  void act.run(
    async () => {
      const path = '/api/document-folders' + (selected.value ? '/' + selected.value : '')
      await write(
        path,
        remove ? 'DELETE' : selected.value ? 'PATCH' : 'POST',
        remove
          ? undefined
          : { project_id: props.project, name: name.value.trim(), parent_id: parent.value || null }
      )
      selected.value = 0
      choose()
      emit('change')
    },
    remove ? '已删除文件夹' : '已保存文件夹'
  )
}
</script>
<template>
  <details class="panel formbox">
    <summary>管理文件夹</summary>
    <form class="feature-stack" @submit.prevent="submit()" style="margin-top: 1rem">
      <label class="field">
        文件夹
        <select v-model.number="selected" @change="choose">
          <option :value="0">新建文件夹</option>
          <option v-for="f in tree" :key="f.id" :value="f.id">{{ f.path }}</option>
        </select>
      </label>
      <label class="field">
        名称
        <input v-model.trim="name" required maxlength="300" />
      </label>
      <label class="field">
        上级文件夹
        <select v-model.number="parent">
          <option :value="0">根目录</option>
          <option v-for="f in destinations" :key="f.id" :value="f.id">{{ f.path }}</option>
        </select>
      </label>
      <div class="actions">
        <button class="button" :disabled="act.pending.value || !name">保存文件夹</button>
        <button v-if="selected" class="button danger" type="button" @click="submit(true)">
          删除
        </button>
      </div>
      <p v-if="act.error.value" class="error">{{ act.error.value }}</p>
      <p role="status" class="feedback">{{ act.feedback.value }}</p>
    </form>
  </details>
</template>
