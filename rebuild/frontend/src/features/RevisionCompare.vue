<script setup lang="ts">
import { onMounted, ref, shallowRef, watch } from 'vue'
import type { RevisionDiffBlock } from '../../../../src/frontend/src/app/shared/utils/revision-diff'
import { getSnapshot } from './revisions'

const props = defineProps<{ documentId: number; current: number; initial: number }>()
const emit = defineEmits<{ close: [] }>()
const modal = ref<HTMLDialogElement>()
const before = ref(props.initial === props.current ? Math.max(1, props.current - 1) : props.initial)
const after = ref(props.current)
const blocks = shallowRef<RevisionDiffBlock[]>([])
const busy = ref(false),
  problem = ref('')
watch(
  [before, after],
  async ([oldNumber, newNumber], _, cleanup) => {
    const controller = new AbortController()
    let worker: Worker | undefined
    cleanup(() => {
      controller.abort()
      worker?.terminate()
    })
    blocks.value = []
    problem.value = ''
    busy.value = false
    if (![oldNumber, newNumber].every((n) => Number.isInteger(n) && n > 0 && n <= props.current)) {
      problem.value = '请输入 1 到 ' + props.current + ' 之间的版本号。'
      return
    }
    if (oldNumber === newNumber) return
    busy.value = true
    try {
      const [a, b] = await Promise.all([
        getSnapshot(props.documentId, oldNumber, controller.signal),
        getSnapshot(props.documentId, newNumber, controller.signal)
      ])
      if (controller.signal.aborted) return
      worker = new Worker(new URL('./compare.worker.ts', import.meta.url), { type: 'module' })
      worker.onmessage = (event) => {
        blocks.value = event.data
        busy.value = false
        worker?.terminate()
      }
      worker.onerror = () => {
        problem.value = '无法计算版本差异。'
        busy.value = false
        worker?.terminate()
      }
      worker.postMessage({
        before: a.title + '\n\n' + a.content,
        after: b.title + '\n\n' + b.content
      })
    } catch (error) {
      if (!controller.signal.aborted) {
        problem.value = error instanceof Error ? error.message : String(error)
        busy.value = false
      }
    }
  },
  { immediate: true }
)
onMounted(() => modal.value?.showModal())
</script>
<template>
  <dialog ref="modal" aria-label="版本对比" class="diff-modal" @close="emit('close')">
    <div class="feature-stack">
      <header class="row-head">
        <h2>版本对比</h2>
        <button class="button" autofocus @click="modal?.close()">关闭</button>
      </header>
      <div class="toolbar">
        <label class="field">
          对比基准
          <input type="number" min="1" :max="current" v-model.number.lazy="before" />
        </label>
        <label class="field">
          目标版本
          <input type="number" min="1" :max="current" v-model.number.lazy="after" />
        </label>
      </div>
      <p v-if="busy" role="status">正在计算差异…</p>
      <p v-else-if="problem" class="error">{{ problem }}</p>
      <p v-else-if="!blocks.some((b) => b.rows.some((r) => r.kind !== 'unchanged'))" class="meta">
        两个版本的标题与正文相同。
      </p>
      <div v-else class="diff-content">
        <template v-for="(b, i) in blocks" :key="i">
          <p v-if="b.kind === 'collapsed'" class="fold">省略 {{ b.hiddenCount }} 行相同内容</p>
          <template v-for="(r, j) in b.rows" :key="j">
            <div v-if="r.kind === 'removed' || r.kind === 'changed'" class="diff-line removed">
              <b>−</b>
              <span>{{ r.oldLineNumber }}</span>
              <code>
                <span
                  v-for="(f, k) in r.oldFragments"
                  :key="k"
                  :class="{ change: f.kind !== 'unchanged' }"
                >
                  {{ f.text }}
                </span>
              </code>
            </div>
            <div
              v-if="r.kind !== 'removed'"
              class="diff-line"
              :class="{ added: r.kind !== 'unchanged' }"
            >
              <b>{{ r.kind === 'unchanged' ? '·' : '+' }}</b>
              <span>{{ r.newLineNumber }}</span>
              <code>
                <span
                  v-for="(f, k) in r.newFragments"
                  :key="k"
                  :class="{ change: f.kind !== 'unchanged' }"
                >
                  {{ f.text }}
                </span>
              </code>
            </div>
          </template>
        </template>
      </div>
    </div>
  </dialog>
</template>
<style scoped>
.diff-modal {
  width: min(95vw, 1100px);
  max-height: 90dvh;
  box-sizing: border-box;
  padding: 1.4rem;
  border: 1px solid var(--border);
  border-radius: 14px;
  background: var(--surface);
  color: var(--text);
}
.diff-modal::backdrop {
  background: #152a32a8;
}
.diff-content {
  max-height: 58vh;
  overflow: auto;
  border: 1px solid var(--border);
  border-radius: 8px;
}
.diff-line {
  display: grid;
  grid-template-columns: 1.2rem 2.4rem minmax(0, 1fr);
  padding: 0.16rem 0.55rem;
  line-height: 1.55;
  font-size: 0.85rem;
}
.diff-line > span {
  color: var(--muted);
  font-variant-numeric: tabular-nums;
}
.diff-line code {
  white-space: pre-wrap;
  word-break: break-word;
}
.diff-line.added {
  background: color-mix(in srgb, #40aa73 14%, var(--surface));
}
.diff-line.removed {
  background: color-mix(in srgb, #fa7e6d 14%, var(--surface));
}
.diff-line .change {
  font-weight: bold;
}
.fold {
  padding: 0.4rem 1rem;
  background: var(--bg);
  color: var(--muted);
  font-size: 0.8rem;
}
</style>
