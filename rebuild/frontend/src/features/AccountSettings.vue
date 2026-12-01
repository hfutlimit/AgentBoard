<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { api, profile } from '../api'
import AccountProjects from './AccountProjects.vue'
import { date, list, useAction, useResource, write } from './support'
interface User {
  id: number
  username: string
  display_name: string
  email?: string
  avatar_url?: string
  is_admin: boolean
}
interface Key {
  id: number
  name: string
  prefix?: string
  key_prefix?: string
  permissions?: string[]
  scopes?: string
  enabled: boolean
  last_used_at?: string
}
const tab = ref('资料'),
  display = ref(''),
  email = ref(''),
  avatar = ref(''),
  oldPass = ref(''),
  password = ref(''),
  repeat = ref('')
const name = ref(''),
  permissions = ref(['api:read']),
  raw = ref('')
const act = useAction()
const account = useResource((signal) => api<User>('/api/auth/me', { signal }))
const keys = useResource((signal) => list<Key>('/api/api-keys', signal))
async function load() {
  await account.load()
  if (account.data.value) {
    const u = account.data.value
    display.value = u.display_name ?? ''
    email.value = u.email ?? ''
    avatar.value = u.avatar_url ?? ''
  }
}
onMounted(load)
function open(t: string) {
  tab.value = t
  raw.value = ''
  act.error.value = ''
  act.feedback.value = ''
  if (t === 'API 密钥') void keys.load()
}
function saveProfile() {
  void act.run(async () => {
    const user = await write<User>('/api/auth/me', 'PATCH', {
      display_name: display.value,
      email: email.value,
      avatar_url: avatar.value
    })
    profile.value = user
    await load()
  }, '账户资料已更新')
}
function changePassword() {
  void act.run(async () => {
    if (password.value !== repeat.value) throw Error('两次输入的新密码不一致')
    await write('/api/auth/change-password', 'POST', {
      current_password: oldPass.value,
      new_password: password.value
    })
    oldPass.value = password.value = repeat.value = ''
  }, '密码已更新')
}
function addKey() {
  void act.run(async () => {
    const value = await write<{ key?: string; raw_key?: string }>('/api/api-keys', 'POST', {
      name: name.value,
      permissions: permissions.value
    })
    raw.value = value.key ?? value.raw_key ?? ''
    name.value = ''
    await keys.load()
  }, '已创建密钥')
}
function revoke(k: Key) {
  if (confirm('撤销密钥「' + k.name + '」？使用此密钥的客户端将无法访问。'))
    void act.run(async () => {
      await write('/api/api-keys/' + k.id, 'DELETE')
      raw.value = ''
      await keys.load()
    }, '已撤销密钥')
}
</script>
<template>
  <header class="feature-header">
    <h1>账户设置</h1>
    <span class="meta">{{ profile?.username }}</span>
  </header>
  <div class="feature-stack">
    <nav aria-label="账户设置" class="toolbar">
      <button
        class="button"
        :class="{ primary: tab === t }"
        v-for="t in ['资料', '密码', '我的项目', 'API 密钥']"
        :key="t"
        @click="open(t)"
      >
        {{ t }}
      </button>
    </nav>
    <p class="error" v-if="act.error.value" role="alert">{{ act.error.value }}</p>
    <p class="feedback" v-if="act.feedback.value" role="status">{{ act.feedback.value }}</p>
    <form v-if="tab === '资料'" class="panel feature-stack" @submit.prevent="saveProfile">
      <p class="error" v-if="account.error.value">
        {{ account.error.value }}
        <button type="button" class="button" @click="load">重试</button>
      </p>
      <label class="field">
        显示名称
        <input v-model="display" maxlength="100" />
      </label>
      <label class="field">
        邮箱
        <input v-model="email" type="email" />
      </label>
      <label class="field">
        头像地址
        <input v-model="avatar" type="url" />
      </label>
      <div>
        <button class="button primary" :disabled="act.pending.value || !account.data.value">
          保存资料
        </button>
      </div>
    </form>
    <form v-else-if="tab === '密码'" class="panel feature-stack" @submit.prevent="changePassword">
      <label class="field">
        当前密码
        <input type="password" required v-model="oldPass" autocomplete="current-password" />
      </label>
      <label class="field">
        新密码
        <input
          type="password"
          required
          minlength="6"
          v-model="password"
          autocomplete="new-password"
        />
      </label>
      <label class="field">
        重复新密码
        <input type="password" required v-model="repeat" autocomplete="new-password" />
      </label>
      <div><button class="button primary" :disabled="act.pending.value">更新密码</button></div>
    </form>
    <AccountProjects v-else-if="tab === '我的项目'" />
    <template v-else>
      <form class="panel feature-stack" @submit.prevent="addKey">
        <label class="field">
          密钥名称
          <input v-model.trim="name" maxlength="100" required />
        </label>
        <div class="toolbar" aria-label="权限">
          <label v-for="p in ['api:read', 'api:write', 'mcp:read', 'mcp:write']" :key="p">
            <input type="checkbox" v-model="permissions" :value="p" />
            {{ p }}
          </label>
        </div>
        <div>
          <button
            class="button primary"
            :disabled="act.pending.value || !permissions.length || !name"
          >
            创建密钥
          </button>
        </div>
        <label class="field" v-if="raw">
          新密钥仅在此显示一次
          <input readonly :value="raw" @focus="($event.target as HTMLInputElement).select()" />
        </label>
      </form>
      <section class="panel">
        <h2>现有密钥</h2>
        <p class="meta" v-if="keys.loading.value">正在加载…</p>
        <p class="error" v-else-if="keys.error.value">{{ keys.error.value }}</p>
        <p v-else-if="!keys.data.value?.length" class="empty">暂无 API 密钥。</p>
        <article class="entry" v-for="k in keys.data.value" :key="k.id">
          <div class="row-head">
            <strong>{{ k.name }}</strong>
            <button v-if="k.enabled" class="button danger" @click="revoke(k)">撤销</button>
          </div>
          <small class="meta">
            {{ k.prefix ?? k.key_prefix }} · {{ k.enabled ? '可用' : '已撤销' }} ·
            {{ k.permissions?.join('、') || '无权限' }} ·
            {{ k.last_used_at ? '最近使用 ' + date(k.last_used_at) : '从未使用' }}
          </small>
        </article>
      </section>
    </template>
  </div>
</template>
