import { onBeforeUnmount, onMounted, ref, watch } from 'vue'
import type { Ref } from 'vue'

export interface DocumentDraft {
  key: string
  revision: number
  title: string
  body: string
  note: string
  saved: string
}
type DraftInput = Pick<DocumentDraft, 'revision' | 'title' | 'body' | 'note'>

/** Each editing session has its own key so edits in a second tab keep both drafts. */
export function useDocumentDrafts(
  documentId: number,
  userId: number,
  editing: Ref<boolean>,
  snapshot: () => DraftInput
) {
  const prefix = 'agentboard.document-draft.' + userId + '.' + documentId + '.'
  const available = ref<DocumentDraft[]>([]),
    storageError = ref(''),
    savedAt = ref('')
  let activeKey = '',
    lastValue = '',
    timer: ReturnType<typeof setTimeout> | undefined
  function refresh() {
    const drafts: DocumentDraft[] = []
    try {
      for (let i = 0; i < localStorage.length; i++) {
        const key = localStorage.key(i)
        if (!key?.startsWith(prefix)) continue
        try {
          const draft = JSON.parse(localStorage.getItem(key) ?? 'null') as DocumentDraft | null
          if (
            draft &&
            typeof draft.body === 'string' &&
            typeof draft.title === 'string' &&
            Number.isInteger(draft.revision)
          )
            drafts.push({ ...draft, key })
        } catch {
          /* Ignore an unreadable older entry while keeping the other drafts recoverable. */
        }
      }
      available.value = drafts.sort((a, b) => b.saved.localeCompare(a.saved))
    } catch {
      storageError.value = '浏览器尚未允许在本机保存草稿。'
    }
  }
  function open(draft?: DocumentDraft) {
    activeKey =
      draft?.key ||
      prefix +
        Array.from(crypto.getRandomValues(new Uint32Array(4)), (n) =>
          n.toString(16).padStart(8, '0')
        ).join('')
    lastValue = JSON.stringify(snapshot())
    storageError.value = ''
    savedAt.value = draft?.saved ?? ''
  }
  function flush() {
    if (timer) clearTimeout(timer)
    if (!editing.value || !activeKey) return true
    const current = snapshot(),
      serialized = JSON.stringify(current)
    if (serialized === lastValue) return true
    const saved = new Date().toISOString()
    try {
      localStorage.setItem(activeKey, JSON.stringify({ ...current, saved }))
      savedAt.value = saved
      lastValue = serialized
      storageError.value = ''
      return true
    } catch {
      storageError.value = '本机存储不可用或空间不足。请保存新版本，或复制正文后离开。'
      return false
    }
  }
  function remove(key = activeKey) {
    if (timer) clearTimeout(timer)
    try {
      if (key) localStorage.removeItem(key)
    } catch {
      storageError.value = '浏览器未能清除本机草稿。'
    }
    if (key === activeKey) {
      activeKey = ''
      lastValue = ''
      savedAt.value = ''
    }
    refresh()
  }
  function unload(event: BeforeUnloadEvent) {
    if (!flush()) {
      event.preventDefault()
      event.returnValue = ''
    }
  }
  function hidden() {
    if (document.visibilityState === 'hidden') flush()
  }
  function otherTab(event: StorageEvent) {
    if (!editing.value && event.key?.startsWith(prefix)) refresh()
  }
  watch(snapshot, () => {
    if (!editing.value || !activeKey) return
    if (timer) clearTimeout(timer)
    timer = setTimeout(flush, 400)
  })
  onMounted(() => {
    refresh()
    window.addEventListener('beforeunload', unload)
    window.addEventListener('pagehide', flush)
    document.addEventListener('visibilitychange', hidden)
    window.addEventListener('storage', otherTab)
  })
  onBeforeUnmount(() => {
    flush()
    window.removeEventListener('beforeunload', unload)
    window.removeEventListener('pagehide', flush)
    document.removeEventListener('visibilitychange', hidden)
    window.removeEventListener('storage', otherTab)
  })
  return { available, savedAt, storageError, open, flush, remove }
}
