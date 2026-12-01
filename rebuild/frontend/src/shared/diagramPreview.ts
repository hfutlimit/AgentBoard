import mermaidAsset from '../../../../src/frontend/public/mermaid.min.js?url'

/** Render user-authored diagrams in an isolated frame. Invalid diagrams keep their source visible. */
export function enhanceDiagrams(container: HTMLElement): () => void {
  const frames = new Map<HTMLIFrameElement, HTMLElement>()
  const resource = new URL(mermaidAsset, location.href)
  for (const code of container.querySelectorAll<HTMLElement>('pre > code.language-mermaid')) {
    const pre = code.parentElement!
    const diagram = document.createElement('iframe')
    diagram.className = 'mermaid-preview'
    diagram.setAttribute('sandbox', 'allow-scripts')
    diagram.title = 'Mermaid 图表'
    diagram.loading = 'lazy'
    const source = JSON.stringify(code.textContent || '').replaceAll('<', '\\u003c')
    const nonce = crypto.randomUUID().replaceAll('-', '')
    diagram.srcdoc = `<!doctype html><html><head><meta charset="utf-8"><meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'nonce-${nonce}'; style-src 'unsafe-inline'; img-src data:; base-uri 'none'; form-action 'none'">
<style>html,body{margin:0;padding:0}#chart svg{display:block;max-width:100%;height:auto;margin:auto}</style></head>
<body><div id="chart"></div><script nonce="${nonce}" src="${resource.href}"></script><script nonce="${nonce}">
(async function() {
  try {
    mermaid.initialize({startOnLoad:false,securityLevel:'strict',flowchart:{htmlLabels:false}});
    const chart=document.getElementById('chart');
    const rendered=await mermaid.render('diagram',${source});
    chart.innerHTML=rendered.svg;
    const size=()=>parent.postMessage({type:'agentboard-diagram',height:chart.getBoundingClientRect().height},'*');
    new ResizeObserver(size).observe(chart);size();
  } catch { parent.postMessage({type:'agentboard-diagram',error:true},'*') }
})()
<\/script></body></html>`
    frames.set(diagram, pre)
    pre.before(diagram)
  }
  function receive(event: MessageEvent) {
    if (event.data?.type !== 'agentboard-diagram') return
    for (const [frame, pre] of frames) {
      if (event.source !== frame.contentWindow) continue
      if (event.data.error) {
        frame.remove()
        return
      }
      const height = Number(event.data.height)
      if (!Number.isFinite(height) || height <= 0) return
      frame.style.height = Math.min(height + 4, 2000) + 'px'
      pre.hidden = true
      return
    }
  }
  window.addEventListener('message', receive)
  return () => {
    window.removeEventListener('message', receive)
    for (const [frame, pre] of frames) {
      frame.remove()
      pre.hidden = false
    }
  }
}
