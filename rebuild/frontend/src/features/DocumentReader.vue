<script setup lang="ts">
import { computed, nextTick, onMounted, onScopeDispose, ref, watch } from 'vue'
import {
  AlignLeft,
  Bookmark,
  ChevronDown,
  ChevronRight,
  ListTree,
  Maximize2,
  Minimize2,
  Minus,
  Plus
} from 'lucide-vue-next'
import { profile } from '../api'
import MarkdownText from '../shared/MarkdownText.vue'
import FindInDocument from './FindInDocument.vue'

const props = defineProps<{ text: string; documentId: number; title?: string }>()
interface Heading {
  id: string
  title: string
  level: number
}
const manuscript = ref<HTMLElement>(),
  headings = ref<Heading[]>([]),
  active = ref(''),
  expanded = ref(true)
const fontSize = ref(17)
const focused = ref(false),
  bookmark = ref(''),
  bookmarkTitle = ref('')
const positionKey = () =>
  profile.value ? 'ab:reader:' + profile.value.id + ':' + props.documentId : null
function recallPosition() {
  const key = positionKey()
  bookmark.value = ''
  bookmarkTitle.value = ''
  if (!key) return
  let stored = ''
  try {
    stored = localStorage.getItem(key) || ''
  } catch {
    return
  }
  const match =
    headings.value.find((h) => h.id === stored) || headings.value.find((h) => h.title === stored)
  if (match && match !== headings.value[0]) {
    bookmark.value = match.id
    bookmarkTitle.value = match.title
  }
}
function savePosition(id: string) {
  const key = positionKey()
  const heading = headings.value.find((h) => h.id === id)
  if (key && heading)
    try {
      localStorage.setItem(key, heading.title)
    } catch {
      /* Private browsing. */
    }
}
function toggleFocus() {
  focused.value = !focused.value
  document.documentElement.classList.toggle('reading-focus', focused.value)
}
function leaveFocus(event: KeyboardEvent) {
  if (event.key === 'Escape' && focused.value) toggleFocus()
}
const prefix = computed(() => 'doc-' + props.documentId + '-section')
let observer: IntersectionObserver | undefined
let ready = false
function setSize(value: number) {
  fontSize.value = Math.max(15, Math.min(23, value))
  try {
    localStorage.setItem('agentboard_reading_font', String(fontSize.value))
  } catch {
    /* private storage */
  }
}
async function indexDocument() {
  await nextTick()
  if (!ready) return
  observer?.disconnect()
  const targets = Array.from(
    manuscript.value?.querySelectorAll<HTMLElement>('.markdown-body :is(h1,h2,h3,h4)[id]') ?? []
  )
  headings.value = targets.map((h) => ({
    id: h.id,
    title: h.textContent?.trim() || '未命名章节',
    level: Number(h.tagName.slice(1))
  }))
  active.value = headings.value[0]?.id ?? ''
  recallPosition()
  observer = new IntersectionObserver(
    (entries) => {
      const visible = entries
        .filter((entry) => entry.isIntersecting)
        .sort((a, b) => a.boundingClientRect.top - b.boundingClientRect.top)
      if (visible.length) {
        active.value = visible[0].target.id
        if (!bookmark.value || active.value !== headings.value[0]?.id) savePosition(active.value)
      }
    },
    { rootMargin: '-8% 0px -65% 0px' }
  )
  targets.forEach((el) => observer?.observe(el))
  const hash = window.location.hash.slice(1)
  if (hash && targets.some((el) => el.id === hash)) jump(hash, false)
}
async function jump(id: string, updateUrl = true) {
  const heading = document.getElementById(id)
  if (!heading || !manuscript.value?.contains(heading)) return
  active.value = id
  savePosition(id)
  if (matchMedia('(max-width: 760px)').matches && expanded.value) {
    expanded.value = false
    await nextTick()
    if (!heading.isConnected) return
  }
  heading.focus({ preventScroll: true })
  heading.scrollIntoView({ behavior: 'auto', block: 'start' })
  if (updateUrl) history.replaceState(history.state, '', '#' + id)
}
onMounted(() => {
  ready = true
  window.addEventListener('keydown', leaveFocus)
  try {
    const size = Number(localStorage.getItem('agentboard_reading_font'))
    if (size >= 15 && size <= 23) fontSize.value = size
  } catch {
    /* private storage */
  }
  expanded.value = !matchMedia('(max-width: 760px)').matches
  void indexDocument()
})
watch([() => props.text, () => props.documentId], indexDocument, { flush: 'post' })
watch(() => profile.value?.id, recallPosition)
onScopeDispose(() => {
  ready = false
  observer?.disconnect()
  window.removeEventListener('keydown', leaveFocus)
  document.documentElement.classList.remove('reading-focus')
})
</script>
<template>
  <div class="reader" :class="{ 'with-outline': headings.length && expanded }">
    <aside class="reading-tools" aria-label="阅读工具">
      <FindInDocument :article="manuscript" :content="text" />
      <button class="reader-control focus-btn" :aria-pressed="focused" @click="toggleFocus">
        <component :is="focused ? Minimize2 : Maximize2" :size="15" />
        {{ focused ? '退出专注阅读' : '专注阅读' }}
      </button>
      <button
        v-if="bookmark"
        class="reader-control bookmark"
        :title="bookmarkTitle"
        @click="
          () => {
            jump(bookmark)
            bookmark = ''
          }
        "
      >
        <Bookmark :size="15" />
        继续上次阅读
      </button>
      <div class="reader-controls">
        <button
          v-if="headings.length"
          class="reader-control"
          :aria-expanded="expanded"
          :aria-controls="prefix + '-index'"
          @click="expanded = !expanded"
        >
          <ListTree :size="16" />
          文档目录
          <component :is="expanded ? ChevronDown : ChevronRight" :size="14" />
        </button>
        <div class="font-scale" aria-label="阅读字号">
          <button
            class="reader-control"
            :disabled="fontSize <= 15"
            aria-label="缩小阅读字号"
            @click="setSize(fontSize - 2)"
          >
            <Minus :size="14" />
          </button>
          <span aria-live="polite">{{ fontSize }} px</span>
          <button
            class="reader-control"
            :disabled="fontSize >= 23"
            aria-label="放大阅读字号"
            @click="setSize(fontSize + 2)"
          >
            <Plus :size="14" />
          </button>
        </div>
      </div>
      <nav
        v-if="headings.length && expanded"
        :id="prefix + '-index'"
        class="outline"
        aria-label="文档章节"
      >
        <a
          v-for="h in headings"
          :key="h.id"
          :href="'#' + h.id"
          :aria-current="active === h.id ? 'location' : undefined"
          :class="{ nested: h.level >= 3 }"
          @click.prevent="jump(h.id)"
        >
          {{ h.title }}
        </a>
      </nav>
    </aside>
    <article
      id="document-content-start"
      ref="manuscript"
      class="manuscript"
      :style="{ '--reading-size': fontSize + 'px' }"
    >
      <h1 v-if="focused && title">{{ title }}</h1>
      <MarkdownText v-if="text" :text="text" :heading-prefix="prefix" />
      <div v-else class="empty">
        <AlignLeft :size="20" />
        这篇文档尚无正文。
      </div>
    </article>
  </div>
</template>
<style scoped>
.reader {
  display: grid;
  gap: 1.35rem;
  min-width: 0;
}
.focus-btn,
.bookmark {
  color: var(--accent) !important;
}
.reader.with-outline {
  grid-template-columns: minmax(150px, 205px) minmax(0, 1fr);
  align-items: start;
}
.reading-tools {
  border-block-end: 1px solid var(--border);
  padding-block: 0.45rem 0.75rem;
  min-width: 0;
}
.with-outline .reading-tools {
  position: sticky;
  top: 4.9rem;
  border: 1px solid var(--border);
  border-radius: 12px;
  background: var(--bg);
  padding: 0.6rem;
}
.reader-controls,
.font-scale {
  display: flex;
  align-items: center;
  gap: 0.45rem;
  flex-wrap: wrap;
}
.reader-controls {
  justify-content: space-between;
}
.reader-control {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: 0.45rem;
  border: 0;
  border-radius: 0.4rem;
  background: transparent;
  color: var(--text);
  padding: 0.38rem;
  font: inherit;
  font-size: 0.82rem;
  font-weight: 600;
  cursor: pointer;
}
.reader-control:hover,
.reader-control:focus-visible {
  background: var(--surface);
}
.font-scale {
  gap: 0.05rem;
  color: var(--muted);
  font-size: 0.72rem;
}
.outline {
  display: grid;
  gap: 0.1rem;
  max-height: 60vh;
  overflow: auto;
  margin-top: 0.6rem;
}
.outline a {
  display: block;
  padding: 0.45rem 0.52rem;
  border-inline-start: 2px solid transparent;
  text-decoration: none;
  color: var(--muted);
  font-size: 0.84rem;
  overflow-wrap: anywhere;
  line-height: 1.45;
}
.outline a.nested {
  padding-inline-start: 1.1rem;
  font-size: 0.79rem;
}
.outline a[aria-current] {
  border-color: var(--accent);
  color: var(--accent);
  background: var(--surface);
  font-weight: 650;
}
.manuscript {
  scroll-margin-top: 5rem;
  width: 100%;
  max-width: 74ch;
  margin: 0 auto;
  font-size: var(--reading-size);
  color: var(--text);
}
.manuscript :deep(.markdown-body) {
  line-height: 1.85;
}
.manuscript :deep(p) {
  margin: 0.9em 0;
}
.manuscript :deep(h1),
.manuscript :deep(h2),
.manuscript :deep(h3) {
  line-height: 1.35;
  letter-spacing: -0.018em;
  scroll-margin-block-start: 6.5rem;
}
.manuscript :deep(h1) {
  font-size: 1.7em;
  margin: 1.45em 0 0.45em;
}
.manuscript :deep(h2) {
  font-size: 1.4em;
  margin: 1.45em 0 0.42em;
  padding-bottom: 0.35em;
  border-bottom: 1px solid var(--border);
}
.manuscript :deep(h3) {
  font-size: 1.15em;
  margin: 1.2em 0 0.3em;
}
.manuscript :deep(blockquote) {
  border-inline-start: 3px solid var(--accent);
  padding: 0.2rem 1rem;
  color: var(--muted);
  margin-inline: 0;
}
.manuscript :deep(code) {
  font-size: 0.9em;
}
.manuscript :deep(img) {
  max-width: 100%;
  height: auto;
}
@media (max-width: 760px) {
  .reader.with-outline {
    grid-template-columns: minmax(0, 1fr);
  }
  .reader .reading-tools,
  .reader.with-outline .reading-tools {
    position: sticky;
    top: 3.15rem;
    z-index: 2;
    background: var(--surface);
    border: 1px solid var(--border);
    border-radius: 9px;
    padding: 0.3rem 0.45rem;
  }
  :global(.reading-focus) .reader .reading-tools {
    top: 0.3rem;
  }
  .reader-controls {
    display: inline-flex;
  }
  .reading-tools:has(.find-box) {
    max-height: 50dvh;
    overflow: auto;
  }
  .outline {
    max-height: 13rem;
  }
  .reader {
    gap: 0.8rem;
  }
  .manuscript :deep(h2),
  .manuscript :deep(h3) {
    scroll-margin-block-start: 7.4rem;
  }
}
</style>
