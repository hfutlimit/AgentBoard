import { onMounted, onUnmounted } from 'vue'
export function useWorkKeys(handle: (key: string, event: KeyboardEvent) => void) {
  function listen(event: KeyboardEvent) {
    if (
      event.defaultPrevented ||
      event.isComposing ||
      event.repeat ||
      event.ctrlKey ||
      event.metaKey ||
      event.altKey ||
      document.querySelector('dialog[open],[role=dialog]')
    )
      return
    if (
      (event.target as HTMLElement | null)?.closest('input,textarea,select,[contenteditable=true]')
    )
      return
    handle(event.key.toLowerCase(), event)
  }
  onMounted(() => window.addEventListener('keydown', listen))
  onUnmounted(() => window.removeEventListener('keydown', listen))
}
