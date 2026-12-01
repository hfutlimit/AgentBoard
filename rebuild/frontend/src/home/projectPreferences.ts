import { ref, watch } from 'vue'
import { profile } from '../api'

export const favoriteProjects = ref<number[]>([])
export const recentProjects = ref<number[]>([])

function read(key: string) {
  try {
    const saved: unknown = JSON.parse(localStorage.getItem(key) ?? '[]')
    return Array.isArray(saved)
      ? [...new Set(saved.filter((id): id is number => Number.isSafeInteger(id) && id > 0))]
      : []
  } catch {
    return []
  }
}

function persist(kind: string, ids: number[]) {
  if (!profile.value) return
  try {
    localStorage.setItem('ab-projects-' + kind + '-' + profile.value.id, JSON.stringify(ids))
  } catch {
    /* Browsers may disable storage. */
  }
}

watch(
  () => profile.value?.id,
  (id) => {
    favoriteProjects.value = []
    recentProjects.value = []
    if (!id) return
    favoriteProjects.value = read('ab-projects-favorite-' + id)
    recentProjects.value = read('ab-projects-recent-' + id)
    // Previous releases kept project IDs in unscoped browser storage. Import them for the first account only.
    try {
      if (!localStorage.getItem('ab-project-preferences-migrated')) {
        favoriteProjects.value = [
          ...new Set([...favoriteProjects.value, ...read('agentboard_favorite_projects')])
        ]
        recentProjects.value = [
          ...new Set([...recentProjects.value, ...read('agentboard_recent_projects')])
        ].slice(0, 5)
        persist('favorite', favoriteProjects.value)
        persist('recent', recentProjects.value)
        localStorage.setItem('ab-project-preferences-migrated', String(id))
      }
    } catch {
      /* In-memory preferences are still usable. */
    }
  },
  { immediate: true, flush: 'sync' }
)

export function toggleFavorite(id: number) {
  favoriteProjects.value = favoriteProjects.value.includes(id)
    ? favoriteProjects.value.filter((item) => item !== id)
    : [...favoriteProjects.value, id]
  persist('favorite', favoriteProjects.value)
}

export function recordVisit(id: number) {
  if (!profile.value || !Number.isSafeInteger(id) || id <= 0) return
  recentProjects.value = [id, ...recentProjects.value.filter((item) => item !== id)].slice(0, 5)
  persist('recent', recentProjects.value)
}
