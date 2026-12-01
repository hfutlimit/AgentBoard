import { computed, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import type { LocationQueryRaw } from 'vue-router'

/** Keep the library's filters shareable and restore them when readers return from a detail page. */
export function useLibraryFilters() {
  const route = useRoute()
  const router = useRouter()
  function value(key: string) {
    const raw = route.query[key]
    return typeof raw === 'string' ? raw : ''
  }
  function update(changes: LocationQueryRaw) {
    void router.replace({ query: { ...route.query, page: undefined, ...changes } })
  }
  function filter(key: string) {
    return computed({
      get: () => value(key),
      set: (next: string) => update({ [key]: next || undefined })
    })
  }
  const project = computed({
    get: () => Number(value('project_id')) || 0,
    set: (next: number) =>
      update({
        project_id: next || undefined,
        folder: undefined,
        author_id: undefined,
        epic_id: undefined
      })
  })
  const page = computed(() => Math.max(1, parseInt(value('page'), 10) || 1))
  const term = ref(value('q'))
  const search = filter('q')
  watch(search, (q) => {
    term.value = q
  })
  return {
    page,
    project,
    search,
    term,
    folder: filter('folder'),
    status: filter('status'),
    type: filter('type'),
    sort: filter('sort'),
    author: filter('author_id'),
    epic: filter('epic_id'),
    view: filter('view'),
    mine: computed({
      get: () => value('mine') === '1',
      set: (on: boolean) => update({ mine: on ? '1' : undefined })
    }),
    gotoPage: (n: number) => update({ page: n > 1 ? n : undefined }),
    reset: () => {
      term.value = ''
      void router.replace({ query: {} })
    }
  }
}
