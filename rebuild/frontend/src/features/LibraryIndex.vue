<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { FileText, MessageSquare, Search, LayoutGrid, List } from 'lucide-vue-next'
import { profile } from '../api'
import FolderBrowser from './FolderBrowser.vue'
import FolderManager from './FolderManager.vue'
import LibraryCreate from './LibraryCreate.vue'
import SearchHighlight from './SearchHighlight.vue'
import {
  allOptions,
  date,
  documentStates,
  documentTypes,
  label,
  list,
  proposalStates,
  query,
  useResource
} from './support'
import type { LibraryItem, ProjectChoice, Folder } from './support'
import { useLibraryFilters } from './useLibraryFilters'
import { useFolderMoves } from './useFolderMoves'
import { flattenFolders } from './folders'

const props = defineProps<{ kind: 'documents' | 'proposals'; project?: number; base: string }>()
const route = useRoute()
const {
  project: projectFilter,
  page,
  search,
  term,
  folder,
  status,
  type,
  sort,
  mine,
  author,
  epic,
  view,
  gotoPage,
  reset
} = useLibraryFilters()
const docs = computed(() => props.kind === 'documents')
const noun = computed(() => (docs.value ? '文档' : '提案'))
const activeProject = computed(() => props.project || projectFilter.value || undefined)
const folderId = computed(() =>
  docs.value && activeProject.value ? Number(folder.value) || undefined : undefined
)
const creating = ref(false)
const router = useRouter()
watch(() => route.query.create, value => {
  if (value !== '1') return
  creating.value = true
  const { create, ...query } = route.query
  void router.replace({ query })
}, { immediate: true })
const options = useResource((signal) =>
  allOptions<ProjectChoice>('/api/projects/center', signal, { scope: 'all' })
)
const projectsById = computed(() => new Map(options.data.value?.map((p) => [p.id, p.name])))
const folders = useResource((signal) =>
  activeProject.value && docs.value
    ? list<Folder>(query('/api/document-folders', { project_id: activeProject.value }), signal)
    : Promise.resolve([])
)
const choices = useResource(async (signal) => {
  if (!activeProject.value || !docs.value) return { authors: [], epics: [] }
  const path = '/api/projects/' + activeProject.value
  const [authors, epics] = await Promise.all([
    allOptions<{ user_id: number; username: string }>(path + '/members', signal),
    allOptions<{ id: number; title: string }>(path + '/epics', signal)
  ])
  return { authors, epics }
})
const breadcrumbs = computed(() => {
  const tree = flattenFolders(folders.data.value ?? [])
  const selected = tree.find((f) => f.id === folderId.value)
  return selected ? tree.filter((f) => f.id === selected.id || selected.parents.includes(f.id)) : []
})
const {
  moving,
  action: moveAction,
  startFolder,
  startDocument,
  drop
} = useFolderMoves(folders.data, refreshFolders)
const limit = 25
const apiPath = computed(() =>
  query('/api/' + props.kind, {
    q: search.value,
    status: status.value,
    project_id: activeProject.value,
    limit: limit + 1,
    offset: (page.value - 1) * limit,
    ...(docs.value
      ? {
          type: type.value,
          sort: sort.value,
          folder_id: folderId.value,
          root_only: !!activeProject.value && folder.value === 'root',
          summary: true,
          epic_id: activeProject.value ? epic.value : undefined,
          author_id: mine.value ? profile.value?.id : activeProject.value ? author.value : undefined
        }
      : {})
  })
)
const { data, loading, error, load } = useResource((signal) =>
  list<LibraryItem>(apiPath.value, signal)
)
const visible = computed(() => data.value?.slice(0, limit) ?? [])
const more = computed(() => (data.value?.length ?? 0) > limit)
const filtered = computed(() =>
  Boolean(
    search.value ||
    status.value ||
    type.value ||
    mine.value ||
    folder.value ||
    projectFilter.value ||
    sort.value ||
    author.value ||
    epic.value
  )
)
onMounted(options.load)
watch(
  activeProject,
  () => {
    folders.data.value = undefined
    choices.data.value = undefined
    void folders.load()
    void choices.load()
  },
  { immediate: true }
)
watch(apiPath, () => void load(), { immediate: true })
async function refreshFolders() {
  await folders.load()
  if (folderId.value && !folders.data.value?.some((f) => f.id === folderId.value)) folder.value = ''
  else await load()
}
</script>
<template>
  <header class="feature-header">
    <h1>{{ noun }}中心</h1>
    <button class="button primary" :aria-expanded="creating" @click="creating = !creating">
      {{ creating ? '关闭表单' : '新建' + noun }}
    </button>
  </header>
  <LibraryCreate
    v-if="creating"
    :kind="kind"
    :base="base"
    :project="project"
    :selected-project="activeProject"
    :folder="folderId"
    :projects="options.data.value ?? []"
    @close="creating = false"
  />
  <p v-if="options.error.value" class="error" role="alert">
    {{ options.error.value }}
    <button class="button" @click="options.load">重新加载项目</button>
  </p>
  <div class="library-layout" :class="{ divided: docs && activeProject }">
    <aside v-if="docs && activeProject" :key="activeProject" class="library-aside panel">
      <p v-if="folders.loading.value && !folders.data.value" class="meta" role="status">正在加载文件夹…</p>
      <p v-if="folders.error.value" class="error" role="alert">
        {{ folders.error.value }}
        <button class="button" @click="folders.load">重试</button>
      </p>
      <template v-if="folders.data.value">
        <FolderBrowser
          :folders="folders.data.value ?? []"
          :selected="folder"
          :dragging="!!moving"
          @select="folder = $event"
          @drag-folder="startFolder"
          @drag-end="moving = undefined"
          @drop-on="drop"
        />
        <FolderManager
          :project="activeProject"
          :folders="folders.data.value ?? []"
          @change="refreshFolders"
        />
      </template>
    </aside>
    <section class="panel library-results">
      <form class="library-search" @submit.prevent="search = term.trim()">
        <label class="search-box">
          <Search :size="18" />
          <input
            v-model="term"
            type="search"
            :aria-label="'搜索' + noun"
            :placeholder="'搜索' + noun + '标题或正文'"
            @search="search = term.trim()"
          />
        </label>
        <button class="button">搜索</button>
      </form>
      <div class="toolbar filters">
        <select v-if="!project" aria-label="筛选项目" v-model.number="projectFilter">
          <option :value="0">所有项目</option>
          <option v-for="p in options.data.value" :key="p.id" :value="p.id">{{ p.name }}</option>
        </select>
        <select aria-label="筛选状态" v-model="status">
          <option value="">全部状态</option>
          <option v-for="s in docs ? documentStates : proposalStates" :key="s" :value="s">
            {{ label(s) }}
          </option>
        </select>
        <template v-if="docs">
          <select aria-label="筛选类型" v-model="type">
            <option value="">全部类型</option>
            <option v-for="t in documentTypes" :key="t" :value="t">{{ label(t) }}</option>
          </select>
          <select v-model="sort" aria-label="排序方式">
            <option value="">最近更新</option>
            <option value="created">最近创建</option>
            <option value="title">按标题</option>
          </select>
          <select v-if="activeProject" v-model="author" :disabled="mine" aria-label="筛选作者">
            <option value="">全部作者</option>
            <option
              v-for="p in choices.data.value?.authors"
              :key="p.user_id"
              :value="String(p.user_id)"
            >
              {{ p.username || '用户 #' + p.user_id }}
            </option>
          </select>
          <select v-if="activeProject" v-model="epic" aria-label="筛选 Epic">
            <option value="">全部 Epic</option>
            <option v-for="e in choices.data.value?.epics" :key="e.id" :value="String(e.id)">
              {{ e.title }}
            </option>
          </select>
          <label>
            <input type="checkbox" v-model="mine" />
            我创建的
          </label>
        </template>
        <button class="button" v-if="filtered" @click="reset">重置筛选</button>
      </div>
      <p v-if="choices.error.value" class="error">
        {{ choices.error.value }}
        <button class="button" @click="choices.load">重试筛选项</button>
      </p>
      <p class="error" v-if="moveAction.error.value" role="alert">{{ moveAction.error.value }}</p>
      <p v-if="moveAction.feedback.value" class="feedback" role="status">
        {{ moveAction.feedback.value }}
      </p>
      <div v-if="docs" class="row-head browse-head">
        <nav class="actions crumbs" aria-label="当前目录">
          <button v-if="activeProject" class="crumb" @click="folder = ''">全部文档</button>
          <span v-else>全部文档</span>
          <span v-if="folder === 'root'">/ 根目录</span>
          <template v-for="f in breadcrumbs" :key="f.id">
            <span>/</span>
            <button class="crumb" @click="folder = String(f.id)">{{ f.name }}</button>
          </template>
        </nav>
        <div class="actions modes" role="group" aria-label="文档视图">
          <button :aria-pressed="view !== 'grid'" aria-label="列表视图" @click="view = ''">
            <List :size="16" />
          </button>
          <button :aria-pressed="view === 'grid'" aria-label="卡片视图" @click="view = 'grid'">
            <LayoutGrid :size="16" />
          </button>
        </div>
      </div>
      <p v-if="loading" class="empty" role="status">正在加载{{ noun }}…</p>
      <div v-else-if="error" class="error" role="alert">
        {{ error }}
        <button class="button" @click="load">重试</button>
      </div>
      <template v-else>
        <p v-if="!visible.length" class="empty">
          {{ filtered ? '没有符合条件的' + noun + '。' : '暂无' + noun + '。' }}
        </p>
        <div :class="{ cards: docs && view === 'grid' }">
          <RouterLink
            v-for="row in visible"
            class="entry"
            :key="row.id"
            :draggable="!!activeProject && docs"
            @dragstart="activeProject && docs && startDocument($event, row)"
            @dragend="moving = undefined"
            :to="{ path: base + '/' + row.id, query: route.query }"
          >
            <div class="row-head">
              <strong><SearchHighlight :text="row.title" :query="search" /></strong>
              <span class="pill">{{ label(row.status) }}</span>
            </div>
            <p v-if="row.preview || row.content" class="snippet">
              <SearchHighlight :text="row.preview ?? row.content.slice(0, 200)" :query="search" />
            </p>
            <div class="entry-meta meta">
              <span>{{ projectsById.get(row.project_id) ?? '项目 #' + row.project_id }}</span>
              <span>{{ docs ? label(row.type) : '第 ' + (row.current_round || 0) + ' 轮' }}</span>
              <span v-if="row.author">{{ row.author }}</span>
              <span v-if="docs">
                <FileText :size="13" />
                第 {{ row.current_revision_number || 1 }} 版
              </span>
              <span v-if="docs && row.comment_count">
                <MessageSquare :size="13" />
                {{ row.comment_count }} 条评论
              </span>
              <time :datetime="row.updated_at">{{ date(row.updated_at) }}</time>
            </div>
          </RouterLink>
        </div>
        <div v-if="page > 1 || more" class="actions pagination">
          <button class="button" :disabled="page === 1" @click="gotoPage(page - 1)">上一页</button>
          <span>第 {{ page }} 页</span>
          <button class="button" :disabled="!more" @click="gotoPage(page + 1)">下一页</button>
        </div>
      </template>
    </section>
  </div>
</template>
<style scoped>
.library-layout {
  display: grid;
  gap: 1rem;
  align-items: start;
}
.library-layout.divided {
  grid-template-columns: minmax(12rem, 16rem) minmax(0, 1fr);
}
.browse-head {
  margin: 0.9rem 0 0.4rem;
}
.crumbs {
  font-size: 0.82rem;
  color: var(--muted);
  gap: 0.3rem;
}
.crumb,
.modes button {
  background: none;
  border: none;
  font: inherit;
  color: var(--accent);
  cursor: pointer;
  padding: 0.25rem;
}
.modes {
  gap: 0;
}
.modes button {
  display: grid;
  place-items: center;
  color: var(--muted);
  border: 1px solid var(--border);
  padding: 0.35rem;
}
.modes button[aria-pressed='true'] {
  background: var(--bg);
  color: var(--accent);
}
.cards {
  display: grid;
  gap: 0.7rem;
  grid-template-columns: repeat(auto-fit, minmax(min(100%, 13rem), 1fr));
}
.cards .entry {
  border: 1px solid var(--border);
  border-radius: 0.6rem;
  padding: 0.85rem;
  align-content: start;
}
.library-aside {
  display: grid;
  gap: 1rem;
  position: sticky;
  top: 1rem;
}
.library-aside :deep(details.formbox) {
  margin: 0;
  border-width: 1px 0 0;
  padding: 1rem 0 0;
  border-radius: 0;
}
.library-search {
  display: flex;
  align-items: stretch;
  gap: 0.5rem;
}
.search-box {
  display: flex;
  align-items: center;
  gap: 0.45rem;
  flex: 1;
  min-width: 0;
  border: 1px solid var(--border);
  border-radius: 8px;
  padding-left: 0.7rem;
  color: var(--muted);
}
.search-box:focus-within {
  outline: 2px solid var(--accent);
}
.library-search .search-box input {
  flex: 1;
  border: 0;
  outline: 0;
}
.filters {
  margin: 0.75rem 0 0.6rem;
}
.filters select,
.filters label {
  font-size: 0.82rem;
}
.entry-meta,
.entry-meta span {
  display: flex;
  align-items: center;
}
.entry-meta {
  gap: 0.65rem;
  flex-wrap: wrap;
}
.entry-meta span {
  gap: 0.2rem;
}
.snippet {
  color: var(--muted);
  line-height: 1.5;
  font-size: 0.9rem;
  display: -webkit-box;
  -webkit-line-clamp: 2;
  -webkit-box-orient: vertical;
  overflow: hidden;
}
@media (max-width: 850px) {
  .library-layout.divided {
    grid-template-columns: 1fr;
  }
  .library-aside {
    position: static;
  }
  .library-aside :deep(.folder-tree) {
    max-height: 14rem;
    overflow: auto;
  }
}
</style>
