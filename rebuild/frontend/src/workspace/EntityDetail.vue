<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { RouterLink, useRouter } from 'vue-router'
import { ArrowLeft, ChevronLeft, ChevronRight } from 'lucide-vue-next'
import { api, profile } from '../api'
import {
  items,
  downloadJson,
  entityLink,
  label,
  names,
  typeLabels,
  priorities,
  reasons,
  transitions,
  updateRows,
  useResource,
  write,
  displayError,
  type Discussion,
  type Kind,
  type WorkItem
} from './board'
import ItemEditor from './ItemEditor.vue'
import WorkList from './WorkList.vue'
import TaskTools from './TaskTools.vue'
import SprintPlanning from './SprintPlanning.vue'
import { useWorkKeys } from './useWorkKeys'
import MarkdownText from '../shared/MarkdownText.vue'
import { workerCommentMarkdown } from '../../../../src/frontend/src/app/shared/utils/worker-comment-markdown'
const props = defineProps<{ initial: WorkItem; kind: Kind; project: number; epic?: WorkItem }>()
const router = useRouter(),
  item = ref(props.initial),
  busy = ref(false),
  error = ref(''),
  feedback = ref(''),
  draft = ref(''),
  status = ref(''),
  reason = ref('')
const edit = ref(false),
  create = ref(false),
  confirmDelete = ref(false),
  extra = ref<WorkItem[]>([]),
  hasMore = ref(false)
const revision = ref(0),
  completePrompt = ref(false)
watch(() => router.currentRoute.value.query.create, value => {
  if (props.kind !== 'stories' || value !== '1') return
  create.value = true
  const { create: _, ...query } = router.currentRoute.value.query
  void router.replace({ query })
}, { immediate:true })
if (window.history.state?.editWorkItem) {
  edit.value = true
  window.history.replaceState({ ...window.history.state, editWorkItem: false }, '')
}
useWorkKeys((key, event) => {
  if (key === 'e' && !(event.target as HTMLElement | null)?.closest('[data-row-id]')) {
    event.preventDefault()
    edit.value = true
  }
  if (key === 'n' && canCreate.value) {
    event.preventDefault()
    create.value = true
  }
  if (key === '[' && contextIndex > 0) {
    event.preventDefault()
    void router.push(adjacent(contextIndex - 1))
  }
  if (key === ']' && contextIndex >= 0 && contextIndex < contextIds.length - 1) {
    event.preventDefault()
    void router.push(adjacent(contextIndex + 1))
  }
  if (key === 'v') {
    event.preventDefault()
    void router.push('/project/' + props.project + '/kanban')
  }
})
let alive = true
const pagination = new AbortController()
onBeforeUnmount(() => {
  alive = false
  pagination.abort()
})
const base = `/api/${props.kind}/${props.initial.id}`
const childKind = computed<Kind>(() => (props.kind === 'epics' ? 'stories' : 'tasks'))
const canCreate = computed(() => props.kind === 'epics' || props.kind === 'stories')
const stateOptions = computed(() =>
  props.kind === 'tasks'
    ? transitions[item.value.status] || []
    : ['backlog', 'todo', 'in_progress', 'in_review', 'done', 'blocked'].filter(
        (s) => s !== item.value.status
      )
)
watch(status, () => {
  reason.value = ''
})
const parent = computed(() => {
  if (props.kind === 'stories' && props.epic)
    return { name: props.epic.title, path: entityLink(props.project, 'epics', props.epic.id) }
  if (props.kind === 'tasks' && item.value.story_id)
    return {
      name: 'Story #' + item.value.story_id,
      path: entityLink(props.project, 'stories', item.value.story_id)
    }
  const section =
    props.kind === 'sprints' ? 'sprints' : props.kind === 'tasks' ? 'backlog' : 'epics'
  return {
    name:
      props.kind === 'sprints' ? '全部迭代' : props.kind === 'tasks' ? '项目工作项' : '全部 Epics',
    path: `/project/${props.project}/${section}`
  }
})
const sourcePath = window.history.state?.boardReturn
const indexReturn = window.history.state?.indexReturn
const returnPath =
  typeof sourcePath === 'string' &&
  (sourcePath.startsWith('/project/' + props.project + '/') ||
    /^\/(?:tasks|bugs|epics|stories)?(?:\?|$)/.test(sourcePath) ||
    (window.history.state?.contextProject === props.project &&
      /^\/(story|sprint|epic)\/\d+(?:\?|$)/.test(sourcePath)))
    ? sourcePath
    : ''
const contextIds: number[] = Array.isArray(window.history.state?.boardItems)
  ? window.history.state.boardItems
      .filter((i: unknown) => typeof i === 'number' && Number.isSafeInteger(i))
      .slice(0, 20)
  : []
const contextIndex = contextIds.indexOf(item.value.id)
function adjacent(index: number) {
  return {
    path: entityLink(props.project, props.kind, contextIds[index]),
    state: { boardReturn: returnPath, boardItems: contextIds, contextProject: props.project }
  }
}
function childUrl(offset: number) {
  if (props.kind === 'sprints')
    return `/api/tasks?project_id=${props.project}&sprint_id=${props.initial.id}&limit=100&offset=${offset}`
  return base + '/' + childKind.value + `?limit=100&offset=${offset}`
}
const {
  data: children,
  error: childError,
  reload: reloadChildren,
  loading: childLoading
} = useResource(
  () => base,
  async (signal) => {
    if (props.kind === 'tasks') return []
    const response = await api<WorkItem[] | { items: WorkItem[]; total: number }>(childUrl(0), {
      signal
    })
    const result = items(response)
    extra.value = []
    hasMore.value = Array.isArray(response) ? result.length >= 100 : result.length < response.total
    return result
  }
)
const {
  data: comments,
  error: commentError,
  reload: reloadComments,
  loading: commentLoading
} = useResource(
  () => base,
  async (signal) => {
    if (props.kind === 'sprints') return []
    return items(await api<Discussion[] | { items: Discussion[] }>(base + '/comments', { signal }))
  }
)
async function run(action: () => Promise<void>, message = '') {
  if (busy.value) return
  error.value = ''
  feedback.value = ''
  busy.value = true
  try {
    await action()
    if (alive) feedback.value = message
  } catch (e) {
    if (alive) error.value = displayError(e)
  } finally {
    busy.value = false
  }
}
async function more(allPages = false) {
  await run(async () => {
    do {
      const current = [...(children.value || []), ...extra.value]
      const response = await api<WorkItem[] | { items: WorkItem[]; total: number }>(
        childUrl(current.length),
        { signal: pagination.signal }
      )
      const known = new Set(current.map((t) => t.id)),
        rows = items(response),
        next = rows.filter((r) => !known.has(r.id))
      extra.value.push(...next)
      hasMore.value =
        next.length > 0 &&
        (Array.isArray(response)
          ? rows.length >= 100
          : current.length + next.length < response.total)
    } while (allPages && hasMore.value && !pagination.signal.aborted)
  })
}
async function update(suffix: string, method: string, body?: unknown) {
  await run(async () => {
    item.value = await write<WorkItem>(base + suffix, method, body)
    status.value = ''
    completePrompt.value = false
    if (props.kind === 'sprints') await refreshPlanning()
  }, '已更新')
}
async function refreshPlanning() {
  revision.value++
  await reloadChildren()
}
function saved(newItem: WorkItem) {
  if (create.value) {
    create.value = false
    void router.push(entityLink(props.project, childKind.value, newItem.id))
  } else {
    item.value = newItem
    edit.value = false
    feedback.value = '已保存'
  }
}
function changed(ids: number[], patch: Partial<WorkItem> | null) {
  const keep = (t: WorkItem) => props.kind !== 'sprints' || t.sprint_id === item.value.id
  children.value = updateRows(children.value || [], ids, patch).filter(keep)
  extra.value = updateRows(extra.value, ids, patch).filter(keep)
  revision.value++
}
function created(copies: WorkItem[]) {
  if (hasMore.value && props.kind === 'stories') void reloadChildren()
  else extra.value = [...copies, ...extra.value]
  revision.value++
}
function remove() {
  return run(async () => {
    await write(base, 'DELETE')
    if (alive) await router.push(parent.value.path)
  })
}
function comment() {
  const content = draft.value.trim()
  if (!content) return
  return run(async () => {
    await write(base + '/comments', 'POST', { author: profile.value?.username || '我', content })
    draft.value = ''
    await reloadComments()
  }, '评论已发表')
}
function deleteComment(id: number) {
  if (window.confirm('删除这条评论？'))
    void run(async () => {
      await write('/api/comments/' + id, 'DELETE')
      await reloadComments()
    }, '评论已删除')
}
</script>
<template>
  <section class="wcontent">
    <div class="head">
      <RouterLink class="back" :to="returnPath && indexReturn ? { ...router.resolve(returnPath), state: { indexReturn } } : returnPath || parent.path">
        <ArrowLeft :size="15" />
        {{ returnPath ? '返回来源列表' : parent.name }}
      </RouterLink>
      <nav
        v-if="contextIndex !== -1 && contextIds.length > 1"
        class="context-switch"
        aria-label="浏览列表中的工作项"
      >
        <RouterLink
          v-if="contextIndex > 0"
          :to="adjacent(contextIndex - 1)"
          aria-label="上一工作项"
        >
          <ChevronLeft :size="17" />
        </RouterLink>
        <span>{{ contextIndex + 1 }} / {{ contextIds.length }}</span>
        <RouterLink
          v-if="contextIndex < contextIds.length - 1"
          :to="adjacent(contextIndex + 1)"
          aria-label="下一工作项"
        >
          <ChevronRight :size="17" />
        </RouterLink>
      </nav>
    </div>
    <header class="head detail-head">
      <div>
        <div class="meta">
          <span>{{ names[kind] }} #{{ item.id }}</span>
          <span :class="['status', item.status]">{{ label(item.status) }}</span>
          <span v-if="item.type">{{ typeLabels[item.type] || item.type }}</span>
          <span v-if="item.priority">{{ priorities[item.priority] || item.priority }}优先级</span>
        </div>
        <h2>{{ item.title }}</h2>
      </div>
      <div class="inline">
        <button @click="edit = true">编辑</button>
        <button class="danger-quiet" @click="confirmDelete = true">删除</button>
      </div>
    </header>
    <div v-if="confirmDelete" class="confirm" role="alert">
      确认删除“{{ item.title }}”及其关联数据？
      <button :disabled="busy" @click="confirmDelete = false">取消</button>
      <button class="danger" :disabled="busy" @click="remove">确认删除</button>
    </div>
    <p v-if="error" class="error" role="alert">{{ error }}</p>
    <p v-if="feedback" class="notice" role="status">{{ feedback }}</p>
    <div class="cols">
      <div class="maincol">
        <article class="panel">
          <h3>{{ kind === 'sprints' ? '迭代目标' : '描述' }}</h3>
          <MarkdownText :text="item.description || item.goal || '尚未填写。'" />
        </article>
        <article v-if="kind === 'tasks'" class="panel">
          <h3>任务规范</h3>
          <MarkdownText :text="item.spec || '尚未填写规范。'" />
        </article>
        <SprintPlanning
          v-if="kind === 'sprints'"
          :project="project"
          :sprint="item"
          :tasks="[...(children || []), ...extra]"
          :revision="revision"
          @changed="refreshPlanning"
        />
        <article v-if="kind !== 'tasks'" class="panel">
          <div class="head">
            <h3>{{ kind === 'epics' ? 'Stories' : '所属任务' }}</h3>
            <button v-if="canCreate" class="primary" @click="create = true">
              新建{{ names[childKind] }}
            </button>
          </div>
          <p v-if="childError" class="error" role="alert">
            {{ childError }}
            <button @click="reloadChildren">重试</button>
          </p>
          <p v-else-if="childLoading" role="status">正在加载子项…</p>
          <WorkList
            v-else
            :rows="[...(children || []), ...extra]"
            :project="project"
            :kind="childKind"
            :empty="'尚无' + names[childKind] + '。'"
            :more="hasMore"
            :loading-more="busy"
            @more="more"
            @all="more(true)"
            @changed="changed"
            @created="created"
          />
        </article>
        <TaskTools v-if="kind === 'tasks'" :item="item" :project="project" />
        <article v-if="kind !== 'sprints'" class="panel">
          <h3>讨论</h3>
          <p v-if="commentError" class="error" role="alert">
            {{ commentError }}
            <button @click="reloadComments">重试</button>
          </p>
          <p v-else-if="commentLoading" role="status">正在加载评论…</p>
          <div v-else-if="comments?.length" class="comments">
            <div v-for="c in comments" :key="c.id">
              <div class="head">
                <strong>{{ c.author }}</strong>
                <small>{{ c.created_at?.slice(0, 16).replace('T', ' ') }}</small>
                <button class="link-button" :disabled="busy" @click="deleteComment(c.id)">
                  删除评论
                </button>
              </div>
              <MarkdownText :text="workerCommentMarkdown(c.content)" />
            </div>
          </div>
          <p v-else class="muted">暂无评论。</p>
          <form @submit.prevent="comment">
            <label>
              添加评论
              <textarea v-model="draft" rows="3" required></textarea>
            </label>
            <button class="primary" :disabled="busy || !draft.trim()">发表评论</button>
          </form>
        </article>
      </div>
      <aside class="panel side">
        <h3>工作流</h3>
        <form
          v-if="kind === 'tasks' || kind === 'epics'"
          @submit.prevent="
            kind === 'tasks'
              ? update('/status', 'PUT', { status, status_reason: reason || undefined })
              : update('', 'PATCH', { status })
          "
        >
          <label>
            变更状态
            <select v-model="status" aria-label="变更状态" required>
              <option value="" disabled>选择目标状态</option>
              <option v-for="s in stateOptions" :key="s" :value="s">{{ label(s) }}</option>
            </select>
          </label>
          <label v-if="kind === 'tasks' && reasons[status]">
            原因
            <select v-model="reason" aria-label="原因" required>
              <option value="" disabled>选择原因</option>
              <option v-for="(name, key) in reasons[status]" :key="key" :value="key">
                {{ name }}
              </option>
            </select>
          </label>
          <button :disabled="busy || !status || (kind === 'tasks' && !!reasons[status] && !reason)">
            更新状态
          </button>
        </form>
        <template v-if="kind === 'stories'">
          <button :disabled="busy" @click="update('', 'PATCH', { in_kanban: !item.in_kanban })">
            {{ item.in_kanban ? '移出看板' : '加入看板' }}
          </button>
          <button
            v-if="item.status === 'backlog'"
            :disabled="busy"
            @click="update('/confirm', 'POST')"
          >
            确认 Story
          </button>
          <button
            v-if="item.status !== 'done'"
            :disabled="busy"
            @click="update('/complete', 'POST')"
          >
            完成 Story
          </button>
          <button
            :disabled="busy"
            @click="
              run(
                () => downloadJson(base + '/export', 'story-' + item.id + '.json'),
                '已导出 Story'
              )
            "
          >
            导出 Story
          </button>
        </template>
        <template v-if="kind === 'sprints'">
          <button
            v-if="item.status === 'planning'"
            :disabled="busy"
            @click="update('/activate', 'POST')"
          >
            开始迭代
          </button>
          <button
            v-if="item.status === 'active' && !completePrompt"
            :disabled="busy"
            @click="
              children?.length || hasMore ? (completePrompt = true) : update('/complete', 'POST')
            "
          >
            完成迭代
          </button>
          <div v-if="completePrompt" class="confirm">
            <p>完成迭代后，未完成任务会移回待办并恢复为待办状态。</p>
            <button @click="completePrompt = false" :disabled="busy">取消</button>
            <button :disabled="busy" @click="update('/complete', 'POST')">确认完成迭代</button>
          </div>
          <p v-if="item.start_date || item.end_date" class="muted">
            {{ item.start_date?.slice(0, 10) || '待定' }} →
            {{ item.end_date?.slice(0, 10) || '待定' }}
          </p>
        </template>
        <p v-if="item.due_date" class="muted">截止于 {{ item.due_date.slice(0, 10) }}</p>
        <p v-if="item.created_at" class="muted">创建于 {{ item.created_at.slice(0, 10) }}</p>
      </aside>
    </div>
    <ItemEditor
      v-if="edit || create"
      :kind="create ? childKind : kind"
      :path="create ? base + '/' + childKind : base"
      :project="project"
      :existing="edit ? item : undefined"
      @close="
        () => {
          edit = false
          create = false
        }
      "
      @saved="saved"
    />
  </section>
</template>
