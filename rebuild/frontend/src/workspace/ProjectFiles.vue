<script setup lang="ts">
import { ref } from 'vue'
import { RouterLink } from 'vue-router'
import { displayError, downloadJson, entityLink, write } from './board'
const props = defineProps<{ project: number; editable: boolean }>()
interface Report {
  imported: { id: number; title: string }[]
  errors: { title: string; error: string }[]
}
const pending = ref<unknown[] | null>(null),
  report = ref<Report>(),
  busy = ref(false),
  error = ref(''),
  fileName = ref('')
let sequence = 0
async function choose(e: Event) {
  const current = ++sequence,
    file = (e.target as HTMLInputElement).files?.[0]
  pending.value = null
  report.value = undefined
  error.value = ''
  fileName.value = file?.name || ''
  if (!file) return
  try {
    const raw = JSON.parse(await file.text())
    const tasks = Array.isArray(raw) ? raw : raw?.tasks
    if (!Array.isArray(tasks) || !tasks.length)
      throw new Error('文件需要包含非空 tasks 数组，或直接提供任务数组。')
    if (current === sequence) pending.value = tasks
  } catch (e) {
    if (current === sequence) error.value = displayError(e)
  }
}
async function save() {
  if (!pending.value || busy.value) return
  busy.value = true
  error.value = ''
  try {
    report.value = await write<Report>('/api/projects/' + props.project + '/import', 'POST', {
      tasks: pending.value
    })
    pending.value = null
  } catch (e) {
    error.value = displayError(e)
  } finally {
    busy.value = false
  }
}
async function download() {
  error.value = ''
  try {
    await downloadJson(
      '/api/projects/' + props.project + '/export',
      'project-' + props.project + '.json'
    )
  } catch (e) {
    error.value = displayError(e)
  }
}
</script>
<template>
  <section class="panel">
    <h3>导出项目数据</h3>
    <p>下载项目、Epic、Story 和任务的 JSON 文件。</p>
    <button @click="download">下载 JSON</button>
    <template v-if="editable">
      <h3>导入任务</h3>
      <p>
        从 JSON
        文件创建项目任务，保留标题、类型、状态、优先级、描述和规范。新任务可从项目工作项列表找到。
      </p>
      <label>
        任务文件
        <input type="file" accept=".json,application/json" :disabled="busy" @change="choose" />
      </label>
      <div v-if="pending" class="confirm-import">
        <strong>{{ fileName }} · {{ pending.length }} 条</strong>
        <button class="primary" :disabled="busy" @click="save">
          {{ busy ? '正在导入…' : '创建 ' + pending.length + ' 个任务' }}
        </button>
      </div>
      <section v-if="report" aria-live="polite">
        <h4>已导入 {{ report.imported.length }} 条，失败 {{ report.errors.length }} 条</h4>
        <ul v-if="report.errors.length">
          <li v-for="(row, index) in report.errors" :key="index">
            {{ row.title }} · {{ row.error }}
          </li>
        </ul>
        <details v-if="report.imported.length">
          <summary>查看已创建的任务</summary>
          <ul>
            <li v-for="row in report.imported" :key="row.id">
              <RouterLink :to="entityLink(project, 'tasks', row.id)">
                #{{ row.id }} {{ row.title }}
              </RouterLink>
            </li>
          </ul>
        </details>
      </section>
    </template>
    <p v-if="error" role="alert" class="error">{{ error }}</p>
  </section>
</template>
<style scoped>
.confirm-import {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 0.6rem;
  flex-wrap: wrap;
}
h4 {
  margin: 0.25rem 0;
}
</style>
