import { nextTick, watch } from 'vue'
import { useRoute } from 'vue-router'
import type { RouteRecordRaw } from 'vue-router'

// The former command palette and saved links used this path after schedules moved into project settings.
export const legacyRoutes: RouteRecordRaw[] = [
  {
    path: '/project/:id(\\d+)/schedules',
    redirect: (to) => ({
      path: '/project/' + to.params.id + '/settings',
      query: to.query,
      hash: to.hash
    })
  }
]

const documentAnchors = new Map<string, '正文' | '评论'>([
  ['#document-content-start', '正文'],
  ['#document-comments-start', '评论']
])

// Called only from DocumentDetail. Wait for the record and its visible panel before scrolling.
export function useLegacyDocumentAnchors(
  ready: () => boolean,
  selectTab: (tab: '正文' | '评论') => void
) {
  const route = useRoute()
  watch(
    [() => route.hash, ready],
    async ([hash, loaded], _previous, onCleanup) => {
      if (!loaded) return
      const tab = documentAnchors.get(hash)
      if (!tab) return
      let active = true
      let frame = 0
      onCleanup(() => {
        active = false
        cancelAnimationFrame(frame)
      })
      selectTab(tab)
      await nextTick()
      if (!active) return
      frame = requestAnimationFrame(() => {
        document.getElementById(hash.slice(1))?.scrollIntoView({ block: 'start', behavior: 'auto' })
      })
    },
    { immediate: true, flush: 'post' }
  )
}
