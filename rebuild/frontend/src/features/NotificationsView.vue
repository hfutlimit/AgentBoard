<script setup lang="ts">
import { onMounted, ref, watch } from 'vue'
import { api } from '../api'
import { date, query, useAction, useResource, write } from './support'
interface Notice {
  id: number
  title: string
  content: string
  is_read: boolean
  link?: string
  created_at: string
}
const page = ref(0),
  unread = ref(false)
const act = useAction()
const { data, error, loading, load } = useResource((signal) =>
  api<{ items: Notice[]; total: number }>(
    query('/api/notifications', { limit: 20, offset: page.value * 20, unread_only: unread.value }),
    { signal }
  )
)
onMounted(load)
watch(unread, () => {
  if (page.value) page.value = 0
  else void load()
})
watch(page, load)
function mark(id?: number, remove = false) {
  if (remove && !confirm('删除这条通知？')) return
  void act.run(
    async () => {
      await write(
        '/api/notifications/' + (id ? id + (remove ? '' : '/read') : 'read-all'),
        remove ? 'DELETE' : 'POST'
      )
      await load()
      if (page.value && !data.value?.items.length) page.value--
    },
    remove ? '已删除通知' : '已标记为已读'
  )
}
function target(link?: string) {
  return link && /^\/(?![\/\\])/.test(link) && !link.includes('\\') ? link : undefined
}
</script>
<template>
  <header class="feature-header">
    <h1>通知</h1>
    <button class="button" :disabled="act.pending.value || !data?.items.length" @click="mark()">
      全部标为已读
    </button>
  </header>
  <section class="panel feature-stack">
    <div class="toolbar">
      <label>
        <input type="checkbox" v-model="unread" />
        仅显示未读
      </label>
      <span v-if="data" class="meta">{{ data.total }} 条通知</span>
    </div>
    <div v-if="error || act.error.value" class="error" role="alert">
      {{ error || act.error.value }}
      <button class="button" @click="load">重试</button>
    </div>
    <p v-if="act.feedback.value" class="feedback" role="status">{{ act.feedback.value }}</p>
    <p v-if="loading" class="empty">正在加载通知…</p>
    <p v-else-if="!error && !data?.items.length" class="empty">
      {{ unread ? '没有未读通知。' : '暂时没有通知。' }}
    </p>
    <article v-for="n in data?.items" :key="n.id" class="entry">
      <div class="row-head">
        <strong>{{ n.title }}</strong>
        <span v-if="!n.is_read" class="pill act">未读</span>
      </div>
      <p>{{ n.content }}</p>
      <small class="meta">{{ date(n.created_at) }}</small>
      <div class="actions">
        <RouterLink
          v-if="target(n.link)"
          :to="target(n.link)!"
          class="button"
          @click="!n.is_read && mark(n.id)"
        >
          查看详情
        </RouterLink>
        <button v-if="!n.is_read" class="button" @click="mark(n.id)">标为已读</button>
        <button class="button danger" @click="mark(n.id, true)">删除</button>
      </div>
    </article>
    <div class="actions pagination" v-if="page || (data?.total ?? 0) > 20">
      <button class="button" :disabled="!page" @click="page--">上一页</button>
      <span>{{ page + 1 }}</span>
      <button class="button" :disabled="(page + 1) * 20 >= (data?.total ?? 0)" @click="page++">
        下一页
      </button>
    </div>
  </section>
</template>
