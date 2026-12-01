<script setup lang="ts">
import { computed, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { Eye, EyeOff, Layers3 } from 'lucide-vue-next'
import { signIn } from './api'

const route = useRoute(),
  router = useRouter()
const register = ref(false),
  visible = ref(false),
  pending = ref(false)
const username = ref(''),
  password = ref(''),
  error = ref('')
const next = computed(() => {
  const value = route.query.next
  return typeof value === 'string' && /^\/(?![\/\\])/.test(value) && !value.startsWith('/login')
    ? value
    : '/'
})
async function submit() {
  pending.value = true
  error.value = ''
  try {
    await signIn(username.value.trim(), password.value, register.value)
    await router.replace(next.value)
  } catch (e) {
    error.value = (e as Error).message
  } finally {
    pending.value = false
  }
}
</script>
<template>
  <main class="login-page">
    <section class="login-card">
      <div class="brand">
        <span class="brand-mark"><Layers3 /></span>
        AgentBoard
      </div>
      <h1>{{ register ? '创建工作台账号' : '登录工作台' }}</h1>
      <form @submit.prevent="submit">
        <label>
          用户名
          <input
            v-model="username"
            name="username"
            required
            autofocus
            autocomplete="username"
            maxlength="128"
          />
        </label>
        <label>
          密码
          <span class="passfield">
            <input
              v-model="password"
              required
              name="password"
              :type="visible ? 'text' : 'password'"
              :autocomplete="register ? 'new-password' : 'current-password'"
              :minlength="register ? 8 : 1"
            />
            <button
              class="icon"
              type="button"
              :aria-label="visible ? '隐藏密码' : '显示密码'"
              @click="visible = !visible"
            >
              <component :is="visible ? EyeOff : Eye" :size="18" />
            </button>
          </span>
        </label>
        <p v-if="error" class="error" role="alert">{{ error }}</p>
        <button class="primary" :disabled="pending">
          {{ pending ? '提交中…' : register ? '注册并进入工作台' : '登录' }}
        </button>
      </form>
      <button
        class="text-btn"
        @click="
          () => {
            register = !register
            error = ''
          }
        "
      >
        {{ register ? '已有账号？登录' : '首次使用？注册账号' }}
      </button>
    </section>
  </main>
</template>
