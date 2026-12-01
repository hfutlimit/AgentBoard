<script setup lang="ts">
import { nextTick, onScopeDispose, ref, shallowRef, watch } from 'vue'
import { ChevronDown, ChevronUp, Search, X } from 'lucide-vue-next'

const props = defineProps<{ article?: HTMLElement; content: string }>()
const open = ref(false),
  query = ref(''),
  input = ref<HTMLInputElement>()
const matches = shallowRef<Range[]>([]),
  position = ref(0)
const highlightName = 'agentboard-reader-hits',
  currentName = 'agentboard-reader-current'
type PaintRegistry = { set(name: string, value: unknown): void; delete(name: string): void }
const browser = window as unknown as {
  CSS?: { highlights?: PaintRegistry }
  Highlight?: new (...ranges: Range[]) => unknown
}
function clearPaint() {
  browser.CSS?.highlights?.delete(highlightName)
  browser.CSS?.highlights?.delete(currentName)
}
function reveal() {
  const range = matches.value[position.value]
  if (!range) return
  if (browser.CSS?.highlights && browser.Highlight) {
    browser.CSS.highlights.set(currentName, new browser.Highlight(range))
  } else {
    const selection = window.getSelection()
    selection?.removeAllRanges()
    selection?.addRange(range)
  }
  const rect = range.getBoundingClientRect()
  if (rect.top < 85 || rect.bottom > window.innerHeight - 24)
    window.scrollBy({ top: rect.top - window.innerHeight * 0.35, behavior: 'auto' })
}
function step(direction: number) {
  if (!matches.value.length) return
  position.value = (position.value + direction + matches.value.length) % matches.value.length
  reveal()
}
function find() {
  clearPaint()
  matches.value = []
  position.value = 0
  const article = props.article,
    term = query.value.trim()
  if (!open.value || !article || !term) return
  const pattern = new RegExp(term.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'), 'giu')
  const walker = document.createTreeWalker(article, NodeFilter.SHOW_TEXT)
  const ranges: Range[] = []
  for (let node = walker.nextNode(); node; node = walker.nextNode()) {
    if (node.parentElement?.closest('[hidden],script,style')) continue
    for (const hit of (node.textContent || '').matchAll(pattern)) {
      const range = document.createRange()
      range.setStart(node, hit.index!)
      range.setEnd(node, hit.index! + hit[0].length)
      ranges.push(range)
    }
  }
  matches.value = ranges
  if (browser.CSS?.highlights && browser.Highlight) {
    const highlight = new browser.Highlight() as { add(range: Range): void }
    ranges.forEach((range) => highlight.add(range))
    browser.CSS.highlights.set(highlightName, highlight)
  }
  reveal()
}
async function toggle() {
  open.value = !open.value
  if (open.value) {
    await nextTick()
    input.value?.focus()
  } else {
    query.value = ''
    clearPaint()
  }
}
watch(
  [query, open, () => props.article, () => props.content],
  (_, __, cleanup) => {
    const timer = window.setTimeout(find, 160)
    cleanup(() => window.clearTimeout(timer))
  },
  { flush: 'post' }
)
onScopeDispose(clearPaint)
</script>
<template>
  <div class="find-tool">
    <button type="button" class="toggle-find" :aria-expanded="open" @click="toggle">
      <Search :size="15" />
      文内查找
    </button>
    <div v-if="open" class="find-box">
      <input
        ref="input"
        v-model="query"
        type="search"
        placeholder="查找正文"
        aria-label="查找正文"
        @keydown.enter.prevent="step($event.shiftKey ? -1 : 1)"
        @keydown.esc.stop.prevent="toggle"
      />
      <div class="find-actions">
        <small role="status">
          {{
            query
              ? matches.length
                ? position + 1 + ' / ' + matches.length
                : '无匹配'
              : '输入关键词'
          }}
        </small>
        <button
          type="button"
          class="icon"
          aria-label="上一个匹配"
          :disabled="!matches.length"
          @click="step(-1)"
        >
          <ChevronUp :size="15" />
        </button>
        <button
          type="button"
          class="icon"
          aria-label="下一个匹配"
          :disabled="!matches.length"
          @click="step(1)"
        >
          <ChevronDown :size="15" />
        </button>
        <button type="button" class="icon" aria-label="关闭文内查找" @click="toggle">
          <X :size="14" />
        </button>
      </div>
    </div>
  </div>
</template>
<style scoped>
.find-tool {
  display: inline-block;
  vertical-align: top;
}
.find-tool:has(.find-box) {
  display: block;
}
.toggle-find {
  display: inline-flex;
  align-items: center;
  gap: 0.4rem;
  background: transparent;
  border: 0;
  color: var(--accent);
  padding: 0.38rem;
  font-size: 0.82rem;
  font-weight: 600;
}
.find-box {
  margin: 0.3rem 0;
}
.find-box input {
  width: 100%;
  font-size: 0.85rem;
}
.find-actions {
  display: flex;
  align-items: center;
  gap: 0.1rem;
}
.find-actions small {
  margin-right: auto;
}
.find-actions button {
  padding: 0.3rem;
}
</style>
<style>
::highlight(agentboard-reader-hits) {
  color: #30250b;
  background: #ffeb9e;
}
::highlight(agentboard-reader-current) {
  color: #241900;
  background: #ffbd58;
}
</style>
