import { onMounted, onScopeDispose, ref, type ShallowRef } from 'vue'

interface AgentIdentity { agent_id:string }
type AgentFrame<T> = {type:'snapshot';agents:T[]} | {type:'agent_state';agent:T} | {type:'agent_deleted';agent_id:string} | {type:'ping'}

export function useAgentPresence<T extends AgentIdentity>(items:ShallowRef<T[] | undefined>) {
  const connected=ref(false)
  let active=true, retry=500, socket:WebSocket | undefined, timer:ReturnType<typeof setTimeout> | undefined
  function connect() {
    const token=localStorage.getItem('agentboard_token')
    if (!active || !token) return
    const url=new URL('/ws/agents',location.href)
    url.protocol=url.protocol==='https:' ? 'wss:' : 'ws:'
    url.searchParams.set('token',token)
    const current=new WebSocket(url)
    socket=current
    current.onmessage=event=>{
      if (!active || socket!==current) return
      let frame:AgentFrame<T>
      try {frame=JSON.parse(event.data)} catch {current.close();return}
      if(frame.type==='snapshot'){connected.value=true;retry=500;items.value=frame.agents}
      if(frame.type==='agent_deleted')items.value=items.value?.filter(a=>a.agent_id!==frame.agent_id)
      if(frame.type==='agent_state'){
        const rows=items.value??[]
        const found=rows.some(a=>a.agent_id===frame.agent.agent_id)
        items.value=found ? rows.map(a=>a.agent_id===frame.agent.agent_id?frame.agent:a) : [frame.agent,...rows]
      }
    }
    current.onclose=()=>{
      connected.value=false
      if (!active) return
      timer=setTimeout(connect,retry)
      retry=Math.min(retry*2,15000)
    }
  }
  onMounted(connect)
  onScopeDispose(()=>{active=false;clearTimeout(timer);socket?.close()})
  return connected
}
