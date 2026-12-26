<script setup lang="ts">
import { computed, watch, nextTick, onMounted, onUnmounted, ref } from 'vue'
import { useRoute, useRouter, onBeforeRouteLeave } from 'vue-router'
import { onDelivered, observeQueue, listQueue } from '../shared/offlineQueue'
import { api, ApiError, offlineOwner, profile, QueuedWrite } from '../api'
import MarkdownText from '../shared/MarkdownText.vue'
import { useLegacyDocumentAnchors } from '../legacyRoutes'
import DocumentReader from './DocumentReader.vue'
import DocumentOrganization from './DocumentOrganization.vue'
import DocumentImageUpload from './DocumentImageUpload.vue'
import DocumentHistoryPanel from './DocumentHistoryPanel.vue'
import { date, label, list, useAction, useResource, write } from './support'
import type { LibraryItem } from './support'
import { useDocumentDrafts, type DocumentDraft } from './useDocumentDrafts'
interface Comment {
  id: number
  author: string
  author_id?: number
  content: string
  created_at: string
}
const props = defineProps<{ id: number; project?: number; base: string }>()
const router = useRouter()
const path = '/api/documents/' + props.id
const {
  data: doc,
  loading,
  error,
  load
} = useResource(async (signal) => {
  const value = await api<LibraryItem>(path, { signal })
  if (props.project && value.project_id !== props.project) throw Error('此文档不属于当前项目')
  return value
})
const comments = useResource((signal) => list<Comment>(path + '/comments', signal))
const act = useAction()
const editing = ref(false),
  title = ref(''),
  body = ref(''),
  note = ref(''),
  baseRevision = ref(0),
  tab = ref('正文')
const preview = ref(false),
  conflict = ref<LibraryItem>()
const reply = ref(''),
  editingComment = ref(0),
  commentBody = ref('')
const next: Record<string, string[]> = {
  draft: ['in_review'],
  in_review: ['approved', 'draft', 'cancelled'],
  approved: ['draft'],
  cancelled: []
}
const drafts = useDocumentDrafts(props.id, profile.value!.id, editing, () => ({
  revision: baseRevision.value,
  title: title.value,
  body: body.value,
  note: note.value
}))
function edit(draft?: DocumentDraft) {
  if (!doc.value) return
  original.value = { title: doc.value.title, body: doc.value.content }
  title.value = draft?.title ?? doc.value.title
  body.value = draft?.body ?? doc.value.content
  note.value = draft?.note ?? ''
  baseRevision.value = draft?.revision ?? doc.value.current_revision_number ?? 0
  preview.value = false
  conflict.value =
    baseRevision.value !== (doc.value.current_revision_number ?? 0) ? doc.value : undefined
  drafts.open(draft)
  editing.value = true
}
const editor = ref<HTMLTextAreaElement>(),
  imageBusy = ref(false)
async function insertImage(markdown: string) {
  const start = editor.value?.selectionStart ?? body.value.length
  const end = editor.value?.selectionEnd ?? start
  body.value = body.value.slice(0, start) + markdown + body.value.slice(end)
  await nextTick()
  editor.value?.focus()
  editor.value?.setSelectionRange(start + markdown.length, start + markdown.length)
}
function discard() {
  if (
    (title.value !== doc.value?.title || body.value !== doc.value?.content || note.value) &&
    !confirm('丢弃本次编辑及其本机草稿？')
  )
    return
  drafts.remove()
  editing.value = false
}
function deleteDraft(key: string) {
  if (confirm('丢弃这份本机草稿？')) drafts.remove(key)
}
onBeforeRouteLeave(() => drafts.flush() || confirm('草稿尚未写入本机，仍要离开？'))
const original = ref({ title: '', body: '' })
const changed = computed(
  () => title.value.trim() !== original.value.title || body.value !== original.value.body
)
function noteToComment() {
  if (reply.value && !confirm('替换评论框中尚未发表的内容？')) return
  reply.value = note.value
  editing.value = false
  drafts.remove()
  switchTab('评论')
}
async function save() {
  if (!changed.value || conflict.value) return
  await act.run(async () => {
    try {
      const saved = await write<LibraryItem>(path + '/revisions', 'POST', {
        expected_revision_number: baseRevision.value,
        title: title.value.trim(),
        content: body.value,
        change_note: note.value.trim()
      })
      if (saved.current_revision_number === baseRevision.value) throw Error('尚未修改内容')
      act.feedback.value = '已保存第 ' + saved.current_revision_number + ' 版'
    } catch (reason) {
      if (reason instanceof ApiError && reason.status === 409) {
        conflict.value = await api<LibraryItem>(path)
        throw Error('已有新版本。请对照下方的最新正文，合并编辑后再保存。')
      }
      throw reason
    }
    drafts.remove()
    editing.value = false
    await load()
  })
}
async function change(status: string) {
  await act.run(async () => {
    await write(path + '/status', 'PUT', { status })
    await load()
  }, '状态已更新')
}
async function remove() {
  if (confirm('删除文档及其评论和版本历史？'))
    await act.run(async () => {
      await write(path, 'DELETE')
      for (const draft of drafts.available.value) drafts.remove(draft.key)
      drafts.remove()
      editing.value = false
      await router.push({ path: props.base, query: router.currentRoute.value.query })
    })
}
const queuedComments = ref<number[]>([])
async function pendingComments() {
  const owner = offlineOwner()
  if (!owner) return
  try {
    const rows = await listQueue(owner)
    if (offlineOwner() === owner)
      queuedComments.value = rows
        .filter((row) => row.path === path + '/comments' && row.method === 'POST')
        .map((row) => row.id)
  } catch {
    /* The queue panel reports unavailable storage. */
  }
}
onMounted(pendingComments)
onUnmounted(observeQueue(pendingComments))
onUnmounted(
  onDelivered((receipt) => {
    if (receipt.owner !== offlineOwner() || receipt.path !== path + '/comments') return
    if (queuedComments.value.includes(receipt.id)) {
      queuedComments.value = queuedComments.value.filter((id) => id !== receipt.id)
      act.feedback.value = '评论已发表'
    }
    if (tab.value === '评论') void comments.load()
  })
)
function modifyComment(id?: number, remove = false) {
  if (remove && !confirm('删除这条评论？')) return
  void act.run(async () => {
    const input = id ? commentBody : reply
    const sent = input.value
    try {
      await write(
        id ? '/api/document-comments/' + id : path + '/comments',
        remove ? 'DELETE' : id ? 'PATCH' : 'POST',
        remove ? undefined : { content: sent.trim(), author: profile.value?.username }
      )
    } catch (error) {
      if (id || !(error instanceof QueuedWrite)) throw error
      if (!queuedComments.value.includes(error.id)) queuedComments.value.push(error.id)
      if (input.value === sent) input.value = ''
      return
    }
    if (!remove && input.value === sent) input.value = ''
    editingComment.value = 0
    act.feedback.value = remove ? '已删除评论' : '已保存评论'
    await comments.load()
  })
}
function switchTab(t: string) {
  tab.value = t
  if (t === '评论') void comments.load()
}
useLegacyDocumentAnchors(() => !!doc.value && !editing.value, switchTab)
const route = useRoute()
watch([doc, () => route.query.resume, drafts.available], () => {
  if (!doc.value || route.query.resume !== '1' || !drafts.available.value.length) return
  if (!editing.value) edit(drafts.available.value[0])
  const { resume, ...query } = route.query
  void router.replace({ query })
})
onMounted(load)
</script>
<template>
  <RouterLink :to="{ path: base, query: $route.query }" class="feature-back">← 文档中心</RouterLink>
  <p v-if="loading && !doc" class="empty">正在加载文档…</p>
  <p v-if="error" class="error">
    {{ error }}
    <button class="button" @click="load">重试</button>
  </p>
  <template v-if="doc && !error">
    <header class="feature-header">
      <div class="compact">
        <h1>{{ doc.title }}</h1>
        <small class="meta">
          {{ label(doc.type) }} · {{ label(doc.status) }} · 第
          {{ doc.current_revision_number || 0 }} 版 · {{ date(doc.updated_at) }}
        </small>
      </div>
      <div class="actions">
        <button v-if="!editing" class="button primary" @click="edit()">编辑文档</button>
        <button class="button danger" @click="remove">删除</button>
      </div>
    </header>
    <div class="feature-stack">
      <p class="error" v-if="act.error.value" role="alert">{{ act.error.value }}</p>
      <p v-if="act.feedback.value" role="status" class="feedback">{{ act.feedback.value }}</p>
      <aside
        v-if="!editing && drafts.available.value.length"
        class="panel compact"
        aria-label="本机草稿"
      >
        <h2>未完成的编辑</h2>
        <div v-for="draft in drafts.available.value" :key="draft.key" class="row-head">
          <span class="meta">第 {{ draft.revision }} 版 · {{ date(draft.saved) }}</span>
          <div class="actions">
            <button class="button" @click="edit(draft)">继续上次编辑</button>
            <button class="button" @click="deleteDraft(draft.key)">丢弃草稿</button>
          </div>
        </div>
      </aside>
      <form v-if="editing" class="panel feature-stack" @submit.prevent="save">
        <div v-if="conflict" class="panel compact">
          <strong>其他成员已保存第 {{ conflict.current_revision_number }} 版</strong>
          <MarkdownText :text="conflict.content" />
          <button
            type="button"
            class="button"
            @click="
              () => {
                if (!conflict) return
                original = { title: conflict.title, body: conflict.content }
                baseRevision = conflict.current_revision_number ?? 0
                conflict = undefined
              }
            "
          >
            已核对最新版本，继续合并编辑
          </button>
        </div>
        <label class="field">
          标题
          <input v-model.trim="title" required maxlength="300" />
        </label>
        <div class="row-head">
          <h2>正文</h2>
          <DocumentImageUpload
            v-if="!preview"
            :project="doc.project_id"
            @insert="insertImage"
            @busy="imageBusy = $event"
          />
          <button
            :disabled="imageBusy"
            class="button"
            type="button"
            :aria-pressed="preview"
            @click="preview = !preview"
          >
            {{ preview ? '继续编辑' : '预览 Markdown' }}
          </button>
        </div>
        <MarkdownText v-if="preview" class="editor-preview" :text="body" />
        <textarea v-else ref="editor" aria-label="正文" v-model="body" rows="15" />
        <p v-if="drafts.storageError.value" class="error" role="alert">
          {{ drafts.storageError.value }}
        </p>
        <small v-else-if="drafts.savedAt.value" class="meta">
          草稿已保存在本机 · {{ date(drafts.savedAt.value) }}
        </small>
        <label class="field">
          修改说明
          <input v-model.trim="note" required maxlength="500" />
        </label>
        <p v-if="!changed && !conflict" class="meta">
          尚未修改内容，标题或正文变化后才能保存新版本。
          <button v-if="note" type="button" @click="noteToComment">将说明转为评论</button>
        </p>
        <div class="actions">
          <button
            class="button primary"
            :disabled="act.pending.value || imageBusy || !!conflict || !note || !title || !changed"
          >
            保存新版本
          </button>
          <button type="button" class="button" @click="discard">放弃编辑</button>
        </div>
      </form>
      <section v-else class="panel feature-stack">
        <nav class="toolbar reader-nav" aria-label="文档详情导航">
          <strong class="compact-title">{{ doc.title }}</strong>
          <button
            v-for="t in ['正文', '评论', '版本历史']"
            :key="t"
            class="button"
            :class="{ primary: tab === t }"
            :aria-pressed="tab === t"
            @click="switchTab(t)"
          >
            {{ t }}
          </button>
        </nav>
        <template v-if="tab === '正文'">
          <DocumentReader :text="doc.content" :document-id="doc.id" :title="doc.title" />
          <div class="actions">
            <span v-if="next[doc.status]?.length" class="meta">变更状态</span>
            <button
              v-for="s in next[doc.status]"
              :key="s"
              class="button"
              :disabled="act.pending.value"
              @click="change(s)"
            >
              {{ label(s) }}
            </button>
          </div>
          <DocumentOrganization :doc="doc" @changed="load" />
        </template>
        <template v-else-if="tab === '评论'">
          <h2 id="document-comments-start">评论</h2>
          <p v-if="queuedComments.length" class="meta" role="status">
            {{ queuedComments.length }} 条评论待同步，请勿重复提交。
          </p>
          <p v-if="comments.loading.value" class="meta">正在加载评论…</p>
          <p v-else-if="comments.error.value" class="error">{{ comments.error.value }}</p>
          <p v-else-if="!comments.data.value?.length" class="empty">暂无评论。</p>
          <article v-for="c in comments.data.value" :key="c.id" class="entry">
            <div class="row-head">
              <strong>{{ c.author || '成员' }}</strong>
              <small class="meta">{{ date(c.created_at) }}</small>
            </div>
            <form
              v-if="editingComment === c.id"
              class="compact"
              @submit.prevent="modifyComment(c.id)"
            >
              <textarea v-model.trim="commentBody" aria-label="修改评论" required />
              <div class="actions">
                <button class="button" :disabled="act.pending.value">保存评论</button>
                <button type="button" class="button" @click="editingComment = 0">取消</button>
              </div>
            </form>
            <template v-else>
              <MarkdownText :text="c.content" />
              <div
                v-if="
                  profile?.is_admin || profile?.id === c.author_id || profile?.username === c.author
                "
                class="actions"
              >
                <button
                  class="button"
                  @click="
                    () => {
                      editingComment = c.id
                      commentBody = c.content
                    }
                  "
                >
                  编辑
                </button>
                <button class="button danger" @click="modifyComment(c.id, true)">删除</button>
              </div>
            </template>
          </article>
          <form class="compact" @submit.prevent="modifyComment()">
            <label class="field">
              添加评论
              <textarea v-model.trim="reply" required />
            </label>
            <div>
              <button class="button primary" :disabled="!reply || act.pending.value">
                发表评论
              </button>
            </div>
          </form>
        </template>
        <DocumentHistoryPanel
          v-else
          :document-id="doc.id"
          :current="doc.current_revision_number ?? 0"
          @changed="load"
        />
      </section>
    </div>
  </template>
</template>

<style scoped>
#document-comments-start {
  scroll-margin-top: 5rem;
}
.reader-nav {
  position: sticky;
  top: 0;
  z-index: 3;
  background: var(--surface);
  padding: 0.55rem 0;
  border-bottom: 1px solid var(--border);
}
.compact-title {
  flex: 1;
  min-width: 6rem;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  font-size: 0.88rem;
}
@media (max-width: 600px) {
  .compact-title {
    display: none;
  }
  .reader-nav .button {
    flex: 1;
  }
}
</style>
