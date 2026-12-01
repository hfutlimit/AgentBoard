<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref } from 'vue'
import { ImagePlus } from 'lucide-vue-next'
import { api } from '../api'
import { useResource } from './support'

const props = defineProps<{ project: number }>()
const emit = defineEmits<{ insert: [markdown: string]; busy: [value: boolean] }>()
const path = '/api/projects/' + props.project + '/cos'
const config = useResource((signal) => api<{ configured: boolean }>(path + '/config', { signal }))
const picker = ref<HTMLInputElement>(),
  uploading = ref(false),
  error = ref('')
const controller = new AbortController()
onMounted(config.load)
onBeforeUnmount(() => {
  controller.abort()
  emit('busy', false)
})
async function upload(event: Event) {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  input.value = ''
  if (!file || uploading.value) return
  error.value = ''
  if (file.size > 10 * 1024 * 1024) {
    error.value = '图片不能超过 10 MB。'
    return
  }
  if (!['image/png', 'image/jpeg', 'image/gif', 'image/webp'].includes(file.type)) {
    error.value = '请选择 PNG、JPEG、GIF 或 WebP 图片。'
    return
  }
  const form = new FormData()
  form.set('file', file)
  uploading.value = true
  emit('busy', true)
  try {
    const { key } = await api<{ key: string }>(path + '/upload', {
      method: 'POST',
      body: form,
      signal: controller.signal
    })
    const filename = key.split('/').at(-1) ?? ''
    if (!/^[0-9a-f]{32}\.(?:png|jpe?g|gif|webp)$/i.test(filename))
      throw Error('未取得可供文档使用的图片地址。')
    const alt = file.name.replace(/[\[\]\\\r\n]/g, ' ').trim() || '图片'
    emit('insert', '![' + alt + '](' + path + '/images/' + filename + ')')
  } catch (e) {
    if (!controller.signal.aborted) error.value = e instanceof Error ? e.message : String(e)
  } finally {
    uploading.value = false
    emit('busy', false)
  }
}
</script>
<template>
  <div v-if="config.data.value?.configured" class="compact">
    <input
      ref="picker"
      type="file"
      hidden
      accept="image/png,image/jpeg,image/gif,image/webp"
      @change="upload"
    />
    <button type="button" class="button upload" :disabled="uploading" @click="picker?.click()">
      <ImagePlus :size="15" />
      {{ uploading ? '正在上传…' : '插入图片' }}
    </button>
    <p class="error" v-if="error" role="alert">{{ error }}</p>
  </div>
</template>
<style scoped>
.upload {
  display: inline-flex;
  align-items: center;
  gap: 0.35rem;
}
</style>
