<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { api, ApiError } from '../api'
import MarkdownText from '../shared/MarkdownText.vue'
import RevisionCompare from './RevisionCompare.vue'
import { getSnapshot } from './revisions'
import type { RevisionSummary } from './revisions'
import { date, list, query, useAction, useResource, write } from './support'

const props = defineProps<{ documentId: number; current: number }>()
const emit = defineEmits<{ changed: [] }>()
const path = computed(() => '/api/documents/' + props.documentId + '/revisions')
const pageSize = 15
const page = ref(0),
  viewing = ref(0),
  comparing = ref(0),
  restoring = ref(0),
  expected = ref(0),
  latest = ref(0),
  reason = ref('')
const versions = useResource((signal) =>
  list<RevisionSummary>(
    query(path.value, { summary: true, limit: pageSize + 1, offset: page.value * pageSize }),
    signal
  )
)
const visible = computed(() => versions.data.value?.slice(0, pageSize) ?? [])
const snapshot = useResource((signal) => getSnapshot(props.documentId, viewing.value, signal))
const act = useAction()
watch(
  [page, () => props.current],
  () => {
    viewing.value = 0
    restoring.value = 0
    latest.value = 0
    void versions.load()
  },
  { immediate: true }
)
function view(number: number) {
  viewing.value = viewing.value === number ? 0 : number
  if (viewing.value) void snapshot.load()
}
function beginRestore(number: number) {
  restoring.value = number
  expected.value = props.current
  latest.value = 0
  reason.value = ''
}
function restore() {
  if (latest.value > expected.value) return
  void act.run(async () => {
    try {
      await write(path.value + '/restore', 'POST', {
        revision_number: restoring.value,
        expected_revision_number: expected.value,
        change_note: reason.value.trim()
      })
    } catch (error) {
      if (!(error instanceof ApiError) || error.status !== 409) throw error
      const doc = await api<{ current_revision_number: number }>(
        '/api/documents/' + props.documentId
      )
      latest.value = doc.current_revision_number
      comparing.value = expected.value
      return
    }
    act.feedback.value = '已恢复为一个新版本'
    restoring.value = 0
    page.value = 0
    emit('changed')
  })
}
</script>
<template>
  <p v-if="versions.loading.value" class="meta" role="status">正在加载版本…</p>
  <p v-else-if="versions.error.value" class="error" role="alert">
    {{ versions.error.value }}
    <button class="button" @click="versions.load">重试</button>
  </p>
  <p v-else-if="!visible.length" class="empty">暂无版本记录。</p>
  <p v-if="act.error.value" class="error" role="alert">{{ act.error.value }}</p>
  <p v-if="act.feedback.value" role="status" class="feedback">{{ act.feedback.value }}</p>
  <article v-for="r in visible" :key="r.id" class="entry">
    <div class="row-head">
      <strong>第 {{ r.revision_number }} 版 · {{ r.change_note }}</strong>
      <small class="meta">{{ r.author }} {{ date(r.created_at) }}</small>
    </div>
    <p v-if="r.restored_from_revision" class="meta">恢复自第 {{ r.restored_from_revision }} 版</p>
    <div class="actions">
      <button
        class="button"
        :aria-expanded="viewing === r.revision_number"
        @click="view(r.revision_number)"
      >
        {{ viewing === r.revision_number ? '收起' : '查看快照' }}
      </button>
      <button v-if="current > 1" class="button" @click="comparing = r.revision_number">
        对比版本
      </button>
      <button
        v-if="r.revision_number !== current"
        class="button"
        @click="beginRestore(r.revision_number)"
      >
        恢复此版本
      </button>
    </div>
    <template v-if="viewing === r.revision_number">
      <p v-if="snapshot.loading.value" role="status" class="meta">正在加载快照…</p>
      <p v-else-if="snapshot.error.value" class="error" role="alert">
        {{ snapshot.error.value }}
        <button class="button" @click="snapshot.load">重试</button>
      </p>
      <div v-else-if="snapshot.data.value" class="snapshot feature-stack">
        <h3>{{ snapshot.data.value.title }}</h3>
        <MarkdownText :text="snapshot.data.value.content" />
      </div>
    </template>
    <form v-if="restoring === r.revision_number" class="compact restore" @submit.prevent="restore">
      <label class="field">
        恢复第 {{ r.revision_number }} 版的原因
        <input v-model.trim="reason" required maxlength="500" />
      </label>
      <div class="actions">
        <template v-if="latest > expected">
          <p role="alert">文档已更新至第 {{ latest }} 版，本次未恢复。核对后再确认。</p>
          <button type="button" @click="comparing = expected">查看新增差异</button>
          <button type="button" @click="expected = latest">已核对第 {{ latest }} 版</button>
        </template>
        <button v-else class="button primary" :disabled="!reason || act.pending.value">
          确认恢复
        </button>
        <button class="button" type="button" @click="restoring = 0">取消</button>
      </div>
    </form>
  </article>
  <div v-if="page || (versions.data.value?.length ?? 0) > pageSize" class="actions pagination">
    <button class="button" :disabled="!page" @click="page--">上一页</button>
    <span>第 {{ page + 1 }} 页</span>
    <button
      class="button"
      :disabled="(versions.data.value?.length ?? 0) <= pageSize"
      @click="page++"
    >
      下一页
    </button>
  </div>
  <RevisionCompare
    v-if="comparing"
    :document-id="documentId"
    :current="latest || current"
    :initial="comparing"
    @close="comparing = 0"
  />
</template>
<style scoped>
.snapshot,
.restore {
  margin-top: 0.5rem;
  border-inline-start: 2px solid var(--border);
  padding: 0.3rem 1rem;
}
</style>
