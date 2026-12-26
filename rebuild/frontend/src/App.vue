<script setup lang="ts">
import { nextTick, onMounted, onUnmounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import {
  Menu,
  Layers3,
  LayoutDashboard,
  FolderKanban,
  FileText,
  MessagesSquare,
  Bot,
  Bell,
  Settings,
  ShieldCheck,
  Activity,
  Search,
  Moon,
  Sun,
  LogOut,
  X
} from 'lucide-vue-next'
import { clearSession, profile, restoreSession } from './api'
import { recordVisit } from './home/projectPreferences'
import OfflineQueueBanner from './shared/OfflineQueueBanner.vue'
import CommandSearch from './home/CommandSearch.vue'

const route = useRoute(),
  router = useRouter()
const nav = [
  { to: '/', name: '我的工作台', icon: LayoutDashboard },
  { to: '/projects', name: '项目中心', icon: FolderKanban },
  { to: '/documents', name: '文档中心', icon: FileText },
  { to: '/proposals', name: '需求提案', icon: MessagesSquare },
  { to: '/agents', name: 'Agent 目录', icon: Bot },
  { to: '/notifications', name: '消息通知', icon: Bell }
]
const dark = ref(localStorage.getItem('ab-theme') === 'dark'),
  search = ref(false),
  mobile = ref(false),
  sessionError = ref('')
watch(
  dark,
  (value) => {
    document.documentElement.dataset.theme = value ? 'dark' : 'light'
    localStorage.setItem('ab-theme', value ? 'dark' : 'light')
  },
  { immediate: true }
)
watch(
  () => route.fullPath,
  () => {
    mobile.value = false
    search.value = false
  }
)
watch(
  [() => route.path, () => profile.value?.id],
  ([path]) => {
    const match = /^\/project\/(\d+)(?:\/|$)/.exec(path)
    if (match) recordVisit(Number(match[1]))
  },
  { immediate: true }
)
const menuTrigger = ref<HTMLButtonElement>(),
  rail = ref<HTMLElement>()
watch(mobile, async (opened) => {
  await nextTick()
  if (opened) rail.value?.querySelector<HTMLAnchorElement>('a')?.focus()
  else if (menuTrigger.value?.getClientRects().length)
    menuTrigger.value.focus({ preventScroll: true })
})
const commandShortcut = /Mac|iPhone|iPad/.test(navigator.platform) ? '⌘ K' : 'Ctrl K'
function logout() {
  clearSession()
  router.replace('/login')
}
function expired() {
  router.replace({ path: '/login', query: { next: route.fullPath } })
}
function keys(e: KeyboardEvent) {
  if (e.key === 'Tab' && mobile.value && rail.value) {
    const links = rail.value.querySelectorAll<HTMLElement>('a[href],button:not(:disabled)')
    if (e.shiftKey && document.activeElement === links[0]) {
      e.preventDefault()
      links[links.length - 1]?.focus()
    }
    if (!e.shiftKey && document.activeElement === links[links.length - 1]) {
      e.preventDefault()
      links[0]?.focus()
    }
  }
  if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k' && route.path !== '/login') {
    e.preventDefault()
    if (mobile.value) mobile.value = false
    search.value = !search.value
  }
  if (e.key === 'Escape') {
    search.value = false
    mobile.value = false
  }
}
async function restore() {
  sessionError.value = ''
  try {
    await restoreSession()
  } catch (e) {
    sessionError.value = (e as Error).message
  }
}
onMounted(() => {
  window.addEventListener('keydown', keys)
  window.addEventListener('session-expired', expired)
  void restore()
})
onUnmounted(() => {
  window.removeEventListener('keydown', keys)
  window.removeEventListener('session-expired', expired)
})
</script>
<template>
  <RouterView v-if="route.path === '/login'" />
  <div v-else class="app-frame">
    <a class="skip" href="#main">跳到主要内容</a>
    <button v-if="mobile" class="scrim" aria-label="关闭导航" @click="mobile = false" />
    <aside ref="rail" id="workspace-navigation" class="rail" :class="{ opened: mobile }">
      <button
        v-if="mobile"
        class="icon rail-close"
        aria-label="关闭工作区导航"
        @click="mobile = false"
      >
        <X :size="18" />
      </button>
      <RouterLink class="brand" to="/">
        <span class="brand-mark"><Layers3 :size="23" /></span>
        AgentBoard
      </RouterLink>
      <nav aria-label="工作区">
        <p class="nav-title">工作区</p>
        <RouterLink
          v-for="n in nav"
          :key="n.to"
          :to="n.to"
          :class="{ selected: n.to === '/projects' && route.path.startsWith('/project/') }"
        >
          <component :is="n.icon" />
          {{ n.name }}
        </RouterLink>
      </nav>
      <nav aria-label="管理">
        <p class="nav-title">管理</p>
        <RouterLink to="/settings">
          <Settings />
          账号设置
        </RouterLink>
        <template v-if="profile?.is_admin">
          <RouterLink to="/admin">
            <ShieldCheck />
            管理后台
          </RouterLink>
          <RouterLink to="/operations">
            <Activity />
            运行监控
          </RouterLink>
        </template>
      </nav>
      <div class="rail-user">
        <span class="avatar">
          {{ (profile?.display_name || profile?.username || '·').slice(0, 1) }}
        </span>
        <div>
          <strong>{{ profile?.display_name || profile?.username || '正在读取' }}</strong>
          <small>{{ profile?.is_admin ? '管理员' : '工作区成员' }}</small>
        </div>
        <button class="icon" title="退出登录" aria-label="退出登录" @click="logout">
          <LogOut :size="17" />
        </button>
      </div>
    </aside>
    <div class="main-column" :inert="mobile">
      <header class="topbar">
        <button
          ref="menuTrigger"
          class="icon mobile-toggle"
          aria-label="打开导航"
          aria-controls="workspace-navigation"
          :aria-expanded="mobile"
          @click="mobile = !mobile"
        >
          <component :is="mobile ? X : Menu" />
        </button>
        <span class="context-title">协作工作台</span>
        <button class="search-trigger" @click="search = true">
          <Search :size="17" />
          <span>搜索工作项</span>
          <kbd>{{ commandShortcut }}</kbd>
        </button>
        <button
          class="icon"
          :aria-label="dark ? '切换浅色主题' : '切换深色主题'"
          @click="dark = !dark"
        >
          <component :is="dark ? Sun : Moon" :size="18" />
        </button>
      </header>
      <main id="main" tabindex="-1">
        <OfflineQueueBanner />
        <div v-if="sessionError" class="error" role="alert">
          {{ sessionError }}
          <button @click="restore">重试</button>
        </div>
        <RouterView v-if="profile" :key="profile.id" />
        <p v-else-if="!sessionError" role="status">正在恢复工作区…</p>
      </main>
    </div>
    <CommandSearch v-if="search" @close="search = false" />
  </div>
</template>
