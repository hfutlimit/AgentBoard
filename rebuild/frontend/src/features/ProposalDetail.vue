<script setup lang="ts">
import { computed, onMounted, ref, onScopeDispose } from 'vue'
import { useRouter } from 'vue-router'
import { api } from '../api'
import MarkdownText from '../shared/MarkdownText.vue'
import { date, label, list, useAction, useResource, write } from './support'
import type { LibraryItem } from './support'
import { useProposalEvents } from './useProposalEvents'
interface Question {
  id: number
  question: string
  answer: string
  unsure: boolean
  answered_at?: string
}
interface Round {
  id: number
  round_no: number
  summary: string
  agent: string
  questions: Question[]
}
interface Ticket {
  id: number
  type: string
  status: string
  ticket_id?: number
  error?: string
}
const props = defineProps<{ id: number; project?: number; base: string }>(),
  router = useRouter(),
  path = '/api/proposals/' + props.id
const {
  data: item,
  loading,
  error,
  load
} = useResource(async (signal) => {
  const value = await api<LibraryItem>(path, { signal })
  if (props.project && props.project !== value.project_id) throw Error('此提案不属于当前项目')
  return value
})
const rounds = useResource((signal) => list<Round>(path + '/rounds', signal)),
  tickets = useResource((signal) => list<Ticket>(path + '/ticket-requests', signal))
const act = useAction(),
  editing = ref(false),
  title = ref(''),
  body = ref(''),
  answers = ref<Record<number, string>>({})
const ticketType = ref('epic'),
  epicId = ref<number>(),
  storyId = ref<number>()
async function reload() {
  await load()
  if (!error.value) await Promise.all([rounds.load(), tickets.load()])
}
useProposalEvents(
  computed(() => item.value?.project_id),
  props.id,
  () => {
    if (!editing.value) void reload()
  }
)
function edit() {
  if (item.value) {
    title.value = item.value.title
    body.value = item.value.content
    editing.value = true
  }
}
function save() {
  void act.run(async () => {
    await write(path, 'PATCH', { title: title.value.trim(), content: body.value })
    editing.value = false
    await reload()
  }, '已保存提案')
}
function status(value: string) {
  if (value === 'cancelled' && !confirm('取消此提案？')) return
  void act.run(async () => {
    await write(path + '/status', 'PUT', { status: value })
    await reload()
  }, '提案状态已更新')
}
function answer(q: Question, unsure = false) {
  void act.run(async () => {
    await write('/api/proposal-questions/' + q.id + '/answer', 'PUT', {
      answer: answers.value[q.id] ?? '',
      unsure
    })
    await reload()
  }, '答复已保存')
}
function convert() {
  void act.run(async () => {
    await write(path + '/ticket-requests', 'POST', {
      type: ticketType.value,
      epic_id: ticketType.value !== 'epic' ? epicId.value : undefined,
      story_id: ['task', 'bug'].includes(ticketType.value) ? storyId.value : undefined
    })
    await reload()
  }, '已提交工单请求')
}
function remove() {
  if (confirm('删除提案及澄清记录？'))
    void act.run(async () => {
      await write(path, 'DELETE')
      await router.push({ path: props.base, query: router.currentRoute.value.query })
    })
}
let timer: ReturnType<typeof setInterval>
onMounted(() => {
  void reload()
  timer = setInterval(() => {
    if (
      !document.hidden &&
      !editing.value &&
      ['queued', 'analyzing', 'answered', 'ticket_preparing'].includes(item.value?.status ?? '') &&
      !loading.value &&
      !act.pending.value
    )
      void reload()
  }, 15000)
})
onScopeDispose(() => clearInterval(timer))
</script>
<template>
  <RouterLink :to="{ path: base, query: $route.query }" class="feature-back">← 提案中心</RouterLink>
  <p class="error" v-if="error">
    {{ error }}
    <button class="button" @click="reload">重试</button>
  </p>
  <p v-if="loading && !item" class="empty">正在加载提案…</p>
  <template v-if="item && !error">
    <header class="feature-header">
      <div class="compact">
        <h1>{{ item.title }}</h1>
        <small class="meta">{{ label(item.status) }} · {{ date(item.updated_at) }}</small>
      </div>
      <div class="actions">
        <button class="button" @click="reload">刷新</button>
        <button
          v-if="!['cancelled', 'ticket_created', 'story_created'].includes(item.status)"
          class="button"
          @click="edit"
        >
          编辑提案
        </button>
        <button class="button danger" @click="remove">删除</button>
      </div>
    </header>
    <div class="feature-stack">
      <p class="error" v-if="act.error.value || item.error" role="alert">
        {{ act.error.value || item.error }}
      </p>
      <p class="feedback" v-if="act.feedback.value" role="status">{{ act.feedback.value }}</p>
      <form v-if="editing" class="panel feature-stack" @submit.prevent="save">
        <label class="field">
          标题
          <input v-model.trim="title" required maxlength="300" />
        </label>
        <label class="field">
          需求描述
          <textarea v-model="body" rows="7" />
        </label>
        <div class="actions">
          <button class="button primary" :disabled="act.pending.value">保存提案</button>
          <button type="button" class="button" @click="editing = false">取消编辑</button>
        </div>
      </form>
      <section v-else class="panel feature-stack">
        <h2>需求描述</h2>
        <MarkdownText v-if="item.content" :text="item.content" />
        <p v-else class="meta">尚无描述。</p>
        <div class="actions">
          <button
            v-if="['draft', 'pending', 'failed'].includes(item.status)"
            class="button primary"
            @click="status('queued')"
          >
            开始澄清
          </button>
          <button
            v-if="
              [
                'draft',
                'pending',
                'queued',
                'analyzing',
                'awaiting',
                'answered',
                'failed'
              ].includes(item.status)
            "
            class="button"
            @click="status('cancelled')"
          >
            取消提案
          </button>
        </div>
      </section>
      <section class="panel feature-stack">
        <h2>澄清记录</h2>
        <p v-if="rounds.error.value" class="error">{{ rounds.error.value }}</p>
        <p v-else-if="!rounds.loading.value && !rounds.data.value?.length" class="meta">
          尚未收到澄清问题。
        </p>
        <article v-for="r in rounds.data.value" :key="r.id" class="entry">
          <h3>第 {{ r.round_no }} 轮 · {{ r.agent }}</h3>
          <MarkdownText v-if="r.summary" :text="r.summary" />
          <div v-for="q in r.questions" :key="q.id" class="compact">
            <strong>{{ q.question }}</strong>
            <p v-if="q.answered_at">{{ q.unsure ? '暂不确定' : q.answer }}</p>
            <form
              v-else-if="item.status === 'awaiting'"
              class="compact"
              @submit.prevent="answer(q)"
            >
              <textarea :aria-label="q.question" v-model="answers[q.id]" required />
              <div class="actions">
                <button class="button primary" :disabled="act.pending.value">提交答复</button>
                <button type="button" class="button" @click="answer(q, true)">暂不确定</button>
              </div>
            </form>
          </div>
        </article>
      </section>
      <section class="panel feature-stack" v-if="item.converged_spec">
        <h2>收敛规格</h2>
        <MarkdownText :text="item.converged_spec" />
      </section>
      <section
        class="panel feature-stack"
        v-if="item.status === 'converged' || tickets.data.value?.length || tickets.error.value"
      >
        <h2>工单转换</h2>
        <p v-if="tickets.error.value" class="error">{{ tickets.error.value }}</p>
        <form v-if="item.status === 'converged'" class="toolbar" @submit.prevent="convert">
          <select v-model="ticketType" aria-label="工单类型">
            <option v-for="t in ['epic', 'story', 'task', 'bug']" :key="t">{{ t }}</option>
          </select>
          <label v-if="ticketType !== 'epic'" class="field">
            所属 Epic 编号
            <input type="number" min="1" v-model.number="epicId" required />
          </label>
          <label v-if="['task', 'bug'].includes(ticketType)" class="field">
            所属 Story 编号
            <input type="number" min="1" v-model.number="storyId" required />
          </label>
          <button class="button primary" :disabled="act.pending.value">生成工单</button>
        </form>
        <p v-for="t in tickets.data.value" :key="t.id">
          {{ t.type }} · {{ label(t.status) }} {{ t.error }}
          <RouterLink
            v-if="t.ticket_id"
            :to="'/' + (t.type === 'bug' ? 'task' : t.type) + '/' + t.ticket_id"
          >
            查看 #{{ t.ticket_id }}
          </RouterLink>
        </p>
      </section>
    </div>
  </template>
</template>
