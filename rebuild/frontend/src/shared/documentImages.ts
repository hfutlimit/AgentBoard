import { api } from '../api'

const projectImage = /^\/api\/projects\/[1-9]\d*\/cos\/images\/[a-f\d]{32}\.(?:png|jpe?g|gif|webp)$/
export function isProjectImage(path: string) {
  return projectImage.test(path)
}

export function loadDocumentImages(container: HTMLElement) {
  const controller = new AbortController()
  const pending = new Map<string, Promise<string>>()
  async function load(img: HTMLImageElement) {
    const path = img.dataset.projectImage ?? ''
    if (!isProjectImage(path)) return
    try {
      if (!pending.has(path))
        pending.set(
          path,
          api<{ url: string }>(path, { signal: controller.signal }).then((result) => {
            const url = new URL(result.url, location.origin)
            if (url.protocol !== 'https:' && url.origin !== location.origin)
              throw Error('Unsupported image URL')
            return url.href
          })
        )
      const url = await pending.get(path)
      if (!controller.signal.aborted && url) img.src = url
    } catch {
      if (!controller.signal.aborted) img.title = '图片暂时无法加载'
    }
  }
  const images = container.querySelectorAll<HTMLImageElement>('img[data-project-image]')
  const observer = new IntersectionObserver(
    (entries) => {
      for (const entry of entries)
        if (entry.isIntersecting) {
          observer.unobserve(entry.target)
          void load(entry.target as HTMLImageElement)
        }
    },
    { rootMargin: '400px' }
  )
  images.forEach((image) => observer.observe(image))
  return () => {
    observer.disconnect()
    controller.abort()
  }
}
