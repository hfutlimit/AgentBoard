import { onMounted, onUnmounted, ref } from 'vue'

export const todayQueues = [
  { id: 'overdue', name: '已逾期' },
  { id: 'due', name: '今天到期' },
  { id: 'reviewer', name: '待我评审' },
  { id: 'ready', name: '可以开始' },
  { id: 'waiting', name: '我的受阻' }
]
export const queues = [
  { id: 'mine', name: '分配给我' },
  { id: 'active', name: '进行中' },
  { id: 'review', name: '待评审' },
  { id: 'blocked', name: '受阻' }
]
export function localDate(now = new Date()) {
  return [
    now.getFullYear(),
    String(now.getMonth() + 1).padStart(2, '0'),
    String(now.getDate()).padStart(2, '0')
  ].join('-')
}
export function useToday() {
  const day = ref(localDate())
  let timer: number
  function refresh() {
    day.value = localDate()
  }
  onMounted(() => {
    timer = window.setInterval(refresh, 30000)
    window.addEventListener('focus', refresh)
  })
  onUnmounted(() => {
    clearInterval(timer)
    window.removeEventListener('focus', refresh)
  })
  return day
}
