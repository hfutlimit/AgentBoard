import { onBeforeUnmount, ref, watch, type Ref } from 'vue'
import { profile } from '../api'

// The form owns the field list. Never serialize unrelated state or credentials.
export function useCreationDraft(
  scope: () => string,
  fields: Record<string, Ref<unknown>>,
  enabled = true
) {
  const account = profile.value!.id
  const key = () => 'ab:new:' + account + ':' + scope()
  const snapshot = () =>
    Object.fromEntries(Object.entries(fields).map(([k, field]) => [k, field.value]))
  const initial = snapshot()
  const notice = ref('')
  const failed = ref(false)
  let active = key()
  let closed = !enabled
  let loading = false
  let timer: ReturnType<typeof setTimeout> | undefined
  function assign(data: Record<string, unknown>) {
    loading = true
    for (const [name, field] of Object.entries(fields)) {
      field.value = Object.hasOwn(data, name) ? data[name] : initial[name]
    }
    loading = false
  }
  function flush() {
    clearTimeout(timer)
    if (closed) return
    try {
      const data = snapshot()
      if (JSON.stringify(data) === JSON.stringify(initial)) {
        localStorage.removeItem(active)
        notice.value = ''
      } else {
        localStorage.setItem(active, JSON.stringify({ data, saved: Date.now() }))
        notice.value = '草稿已保存在本机'
      }
      failed.value = false
    } catch {
      failed.value = true
      notice.value = '本机无法保存草稿，请先复制内容。'
    }
  }
  function restore(keep = false) {
    if (closed) return
    failed.value = false
    try {
      const saved = JSON.parse(localStorage.getItem(active) || 'null')
      if (saved?.data) {
        assign(saved.data)
        notice.value = '已恢复本机草稿'
      } else if (keep) {
        flush()
        return !failed.value
      } else {
        assign(initial)
        notice.value = ''
      }
    } catch {
      notice.value = '本机草稿无法读取'
      failed.value = true
    }
  }
  function finish() {
    closed = true
    clearTimeout(timer)
    try {
      localStorage.removeItem(active)
    } catch {
      notice.value = '未能清除本机草稿'
    }
  }
  function discard() {
    if (!confirm('确定丢弃这份本机草稿并清空表单？')) return
    assign(initial)
    flush()
  }
  function beforeUnload(e: BeforeUnloadEvent) {
    flush()
    if (failed.value) {
      e.preventDefault()
      e.returnValue = ''
    }
  }
  if (enabled) {
    restore()
    watch(
      scope,
      (next, previous) => {
        flush()
        active = key()
        const transfer = previous.endsWith(':0')
        const transferred = restore(transfer)
        if (transferred) {
          try {
            localStorage.removeItem('ab:new:' + account + ':' + previous)
          } catch {
            /* optional */
          }
        }
      },
      { flush: 'sync' }
    )
    watch(
      snapshot,
      () => {
        if (closed || loading) return
        clearTimeout(timer)
        notice.value = '正在保存草稿…'
        timer = setTimeout(flush, 350)
      },
      { flush: 'sync' }
    )
    window.addEventListener('beforeunload', beforeUnload)
    window.addEventListener('pagehide', flush)
    onBeforeUnmount(() => {
      flush()
      window.removeEventListener('beforeunload', beforeUnload)
      window.removeEventListener('pagehide', flush)
    })
  }
  return { notice, failed, discard, finish }
}
