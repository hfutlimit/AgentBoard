import { ref, shallowRef, watch, type Ref } from 'vue'
import { api } from '../api'

export function usePage<T>(url: Ref<string>, revision: Ref<number>) {
  const items = shallowRef<T[]>([])
  const total = ref(0)
  const busy = ref(false)
  const error = ref('')
  watch(
    [url, revision],
    ([path], _, onCleanup) => {
      const controller = new AbortController()
      error.value = ''
      busy.value = Boolean(path)
      if (!path) {
        items.value = []
        total.value = 0
        return
      }
      const timer = window.setTimeout(async () => {
        try {
          const result = await api<{ items: T[]; total: number }>(path, {
            signal: controller.signal
          })
          if (!controller.signal.aborted) {
            items.value = result.items
            total.value = result.total
          }
        } catch (cause) {
          if (!controller.signal.aborted) error.value = (cause as Error).message
        } finally {
          if (!controller.signal.aborted) busy.value = false
        }
      }, 130)
      onCleanup(() => {
        window.clearTimeout(timer)
        controller.abort()
      })
    },
    { immediate: true }
  )
  return { items, total, busy, error }
}
