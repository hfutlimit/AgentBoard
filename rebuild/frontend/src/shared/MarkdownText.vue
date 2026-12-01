<script lang="ts">
import { isProjectImage, loadDocumentImages } from './documentImages'
import MarkdownIt from 'markdown-it'
const markdown = new MarkdownIt({ html: false, linkify: false, breaks: true })
const defaultImage = markdown.renderer.rules.image!
markdown.renderer.rules.image = (tokens, index, options, env, self) => {
  const token = tokens[index]
  const src = token.attrGet('src') ?? ''
  if (isProjectImage(src)) {
    token.attrs = token.attrs?.filter(([key]) => key !== 'src') ?? []
    token.attrSet('data-project-image', src)
  }
  tokens[index].attrSet('loading', 'lazy')
  tokens[index].attrSet('decoding', 'async')
  tokens[index].attrSet('referrerpolicy', 'no-referrer')
  return defaultImage(tokens, index, options, env, self)
}
const defaultHeading = markdown.renderer.rules.heading_open
markdown.renderer.rules.heading_open = (tokens, index, options, env, self) => {
  const token = tokens[index]
  if (env.headingPrefix && /^h[1-4]$/.test(token.tag)) {
    // Preserve h2/h3 fragment URLs created by the original reader.
    const key =
      token.tag === 'h2' || token.tag === 'h3'
        ? String(++env.headingIndex)
        : token.tag + '-' + ++env.extraHeadingIndex
    token.attrSet('id', env.headingPrefix + '-' + key)
    token.attrSet('tabindex', '-1')
  }
  return defaultHeading
    ? defaultHeading(tokens, index, options, env, self)
    : self.renderToken(tokens, index, options)
}
</script>
<script setup lang="ts">
import { computed, ref, watchPostEffect } from 'vue'
import { enhanceDiagrams } from './diagramPreview'
const props = defineProps<{ text: string; headingPrefix?: string }>()
const element = ref<HTMLElement>()
const html = computed(() =>
  markdown.render(props.text || '', {
    headingPrefix: props.headingPrefix,
    headingIndex: 0,
    extraHeadingIndex: 0
  })
)
watchPostEffect((cleanup) => {
  const rendered = html.value,
    container = element.value
  if (!container) return
  const diagrams = rendered.includes('language-mermaid') ? enhanceDiagrams(container) : undefined
  const images = rendered.includes('data-project-image') ? loadDocumentImages(container) : undefined
  cleanup(() => {
    diagrams?.()
    images?.()
  })
})
</script>
<template><div ref="element" class="markdown-body" v-html="html"></div></template>
<style scoped>
.markdown-body {
  overflow-wrap: anywhere;
  line-height: 1.7;
}
.markdown-body :deep(pre) {
  overflow-x: auto;
  padding: 1rem;
  border-radius: 8px;
  background: var(--bg);
}
.markdown-body :deep(table) {
  display: block;
  overflow-x: auto;
  border-collapse: collapse;
}
.markdown-body :deep(td),
.markdown-body :deep(th) {
  border: 1px solid var(--border);
  padding: 0.35rem 0.65rem;
}
.markdown-body :deep(a) {
  color: var(--accent);
  text-decoration: underline;
}
.markdown-body :deep(img) {
  max-width: 100%;
  height: auto;
}
.markdown-body :deep(.mermaid-preview) {
  display: block;
  width: 100%;
  height: 140px;
  border: 0;
  background: #fff;
  border-radius: 6px;
}
.markdown-body :deep(> :first-child) {
  margin-top: 0;
}
</style>
