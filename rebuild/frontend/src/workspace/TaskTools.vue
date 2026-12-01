<script setup lang="ts">
import { computed, ref } from 'vue'
import { RouterLink } from 'vue-router'
import { api } from '../api'
import { displayError, entityLink, items, label, useResource, write, type WorkItem } from './board'
import TaskPicker from './TaskPicker.vue'
const props = defineProps<{ item: WorkItem; project: number }>()
const base = '/api/tasks/' + props.item.id
const tab = ref(''),
  busy = ref(false),
  failure = ref(''),
  target = ref<WorkItem | null>(null),
  relation = ref('blocks'),
  fileInput = ref<HTMLInputElement>()
const tabs: Record<string, string> = {
  attachments: '附件',
  dependencies: '依赖关系',
  runs: '执行记录',
  discussions: 'Agent 协作讨论'
}
interface Attachment {
  id: number
  original_name: string
  size: number
}
interface Dep {
  id: number
  task_id: number
  depends_on_id?: number
  type?: string
  dependency_type?: string
  task?: WorkItem
  incoming?: boolean
}
interface Run {
  id: number
  status: string
  started_at?: string
  summary?: string
  error_message?: string
  output?: string
}
interface Discussion {
  id: number
  subject: string
  status: string
  reviewer_agent: string
  owner_agent: string
  messages: {
    comment_id: number
    agent_id: string
    decision: string
    body: string
    evidence: string[]
  }[]
}
interface Result {
  attachments?: Attachment[]
  dependencies?: Dep[]
  runs?: Run[]
  discussions?: Discussion[]
}
const { data, loading, error, reload } = useResource<Result>(
  () => tab.value,
  async (signal) => {
    failure.value = ''
    switch (tab.value) {
      case 'attachments':
        return {
          attachments: items(
            await api<Attachment[] | { items: Attachment[] }>(base + '/attachments', { signal })
          )
        }
      case 'dependencies': {
        const result = await api<Dep[] | { blockers: Dep[]; blocked_by: Dep[] }>(
          base + '/dependencies',
          { signal }
        )
        return {
          dependencies: Array.isArray(result)
            ? result
            : [
                ...result.blockers.map((d) => ({ ...d, incoming: true })),
                ...result.blocked_by.map((d) => ({ ...d, incoming: false }))
              ]
        }
      }
      case 'runs':
        return { runs: items(await api<Run[] | { items: Run[] }>(base + '/runs', { signal })) }
      case 'discussions':
        return {
          discussions: items(
            await api<{ items: Discussion[] }>(
              `/api/worker-work/discussions?project_id=${props.project}&task_id=${props.item.id}`,
              { signal }
            )
          )
        }
      default:
        return {}
    }
  }
)
const depLabels: Record<string, string> = {
  blocks: '阻塞',
  blocked_by: '被阻塞',
  relates_to: '关联'
}
function relationName(d: Dep) {
  const kind = d.type || d.dependency_type
  if (kind === 'relates_to') return '关联任务'
  if (d.incoming === undefined) return depLabels[kind || ''] || '依赖'
  return (kind === 'blocks') === d.incoming ? '前置任务' : '后续任务'
}
const dependencyId = (d: Dep) =>
  d.task?.id || (d.task_id === props.item.id ? d.depends_on_id : d.task_id) || d.task_id
const count = computed(() => Object.values(data.value || {})[0]?.length || 0)
async function mutate(operation: () => Promise<unknown>) {
  if (busy.value) return
  busy.value = true
  failure.value = ''
  try {
    await operation()
    await reload()
  } catch (e) {
    failure.value = displayError(e)
  } finally {
    busy.value = false
  }
}
function upload() {
  const file = fileInput.value?.files?.[0]
  if (!file) return
  if (file.size > 10 * 1024 * 1024) {
    failure.value = '文件超过 10 MB，请选择较小的文件。'
    return
  }
  const form = new FormData()
  form.append('file', file)
  void mutate(async () => {
    await api(base + '/attachments', { method: 'POST', body: form })
    if (fileInput.value) fileInput.value.value = ''
  })
}
function remove(path: string, name: string) {
  if (window.confirm('确认移除' + name + '？')) void mutate(() => write(path, 'DELETE'))
}
function add() {
  if (!target.value) return
  const payload = { depends_on_id: target.value.id, dependency_type: relation.value }
  void mutate(async () => {
    await write(base + '/dependencies', 'POST', payload)
    target.value = null
  })
}
async function download(file: Attachment) {
  try {
    failure.value = ''
    const token = localStorage.getItem('agentboard_token')
    const r = await fetch('/api/attachments/' + file.id, {
      headers: token ? { Authorization: 'Bearer ' + token } : {}
    })
    if (!r.ok) throw new Error('附件下载失败（HTTP ' + r.status + '）')
    const url = URL.createObjectURL(await r.blob()),
      link = document.createElement('a')
    link.href = url
    link.download = file.original_name
    link.click()
    setTimeout(() => URL.revokeObjectURL(url), 1000)
  } catch (e) {
    failure.value = displayError(e)
  }
}
</script>
<template>
  <section class="panel">
    <div class="segmented" aria-label="任务资源">
      <button
        v-for="(name, k) in tabs"
        :key="k"
        :class="{ chosen: k === tab }"
        :aria-expanded="k === tab"
        @click="tab = tab === k ? '' : k"
      >
        {{ name }}
      </button>
    </div>
    <template v-if="tab">
      <div class="head subsection">
        <h3>{{ tabs[tab] }}</h3>
        <button @click="reload" :disabled="loading || busy">刷新</button>
      </div>
      <p v-if="error || failure" class="error" role="alert">{{ error || failure }}</p>
      <p v-if="loading" role="status">正在加载…</p>
      <template v-else-if="data && !error">
        <p v-if="!count" class="muted">暂无{{ tabs[tab] }}。</p>
        <div v-for="f in data.attachments" :key="f.id" class="line">
          <button class="link-button" @click="download(f)">{{ f.original_name }}</button>
          <small>{{ Math.ceil(f.size / 1024) }} KB</small>
          <button
            :disabled="busy"
            @click="remove('/api/attachments/' + f.id, '附件“' + f.original_name + '”')"
          >
            移除
          </button>
        </div>
        <form v-if="tab === 'attachments'" @submit.prevent="upload">
          <label>
            上传文件
            <input
              ref="fileInput"
              type="file"
              required
              accept=".png,.jpg,.jpeg,.gif,.webp,.pdf,.txt,.md,.csv,.json,.zip,.docx,.xlsx"
            />
          </label>
          <small>支持图片、PDF、文本、Office 文档与 ZIP，每个文件最大 10 MB。</small>
          <button :disabled="busy">上传附件</button>
        </form>
        <div v-for="d in data.dependencies" :key="d.id" class="line">
          <small>{{ relationName(d) }}</small>
          <RouterLink
            :to="{
              path: entityLink(project, 'tasks', dependencyId(d)),
              state: {
                boardReturn: entityLink(project, 'tasks', item.id),
                contextProject: project
              }
            }"
          >
            #{{ dependencyId(d) }} {{ d.task?.title }}
          </RouterLink>
          <span v-if="d.task" :class="['status', d.task.status]">{{ label(d.task.status) }}</span>
          <button
            :disabled="busy"
            @click="remove('/api/dependencies/' + d.id, '与 #' + dependencyId(d) + ' 的依赖关系')"
          >
            移除
          </button>
        </div>
        <form v-if="tab === 'dependencies'" @submit.prevent="add">
          <TaskPicker
            v-model="target"
            :project="project"
            :exclude="[item.id, ...(data.dependencies || []).map(dependencyId)]"
            caption="关联目标任务"
          />
          <label>
            目标任务与当前任务的关系
            <select v-model="relation">
              <option value="blocks">目标是前置任务</option>
              <option value="blocked_by">目标是后续任务</option>
              <option value="relates_to">相关任务</option>
            </select>
          </label>
          <button :disabled="busy || !target || target.id === item.id">添加依赖</button>
        </form>
        <details v-for="r in data.runs" :key="r.id">
          <summary>运行 #{{ r.id }} · {{ label(r.status) }}</summary>
          <pre class="spec">{{ r.output || r.summary || r.error_message || '尚无输出。' }}</pre>
        </details>
        <details v-for="d in data.discussions" :key="d.id" open>
          <summary>讨论 #{{ d.id }} · {{ d.subject }} · {{ label(d.status) }}</summary>
          <p>{{ d.reviewer_agent }} ↔ {{ d.owner_agent }}</p>
          <div v-for="m in d.messages" :key="m.comment_id">
            <strong>{{ m.agent_id }} · {{ m.decision }}</strong>
            <p class="multiline">{{ m.body }}</p>
            <ul>
              <li v-for="e in m.evidence" :key="e">{{ e }}</li>
            </ul>
          </div>
        </details>
      </template>
    </template>
  </section>
</template>
