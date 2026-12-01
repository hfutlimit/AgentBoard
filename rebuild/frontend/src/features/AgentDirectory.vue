<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { date, list, useAction, useResource, write } from './support'
import { useAgentPresence } from './useAgentPresence'
interface Agent {id:number;agent_id:string;name:string;roles:string;capabilities:string;model:string;enabled:boolean;online:boolean;last_heartbeat?:string;probe_message?:string}
const {data,error,loading,load}=useResource(signal=>list<Agent>('/api/agents',signal))
const connected=useAgentPresence(data)
const search=ref(''), state=ref(''), editor=ref<'create'|'edit'>(), agentId=ref(''),name=ref(''),model=ref(''),roles=ref(''),caps=ref(''),cli=ref(''),enabled=ref(true)
const act=useAction()
const visible=computed(()=>(data.value??[]).filter(a=>(a.name+' '+a.agent_id+' '+a.model).toLowerCase().includes(search.value.trim().toLowerCase()) && (!state.value || (state.value==='online'?a.online:!a.online))))
function edit(a?:Agent) {
  editor.value=a?'edit':'create';agentId.value=a?.agent_id??'';name.value=a?.name??'';model.value=a?.model??''
  roles.value=a ? tags(a.roles).join(', ') : '';caps.value=a?.capabilities??'[]';enabled.value=a?.enabled??true;cli.value=''
}
function tags(json:string) {try { const array=JSON.parse(json) as (string|{name:string;level:number})[]; return array.map(a=>typeof a==='string'?a:a.name+' · '+a.level) } catch{return []} }
function save(){ void act.run(async()=>{
  const payload={agent_id:agentId.value,name:name.value.trim(),model:model.value,roles:JSON.stringify(roles.value.split(/[,，]/).map(t=>t.trim()).filter(Boolean)),capabilities:JSON.parse(caps.value),enabled:enabled.value,...(cli.value ? {cli_command:cli.value} : {})}
  await write(editor.value==='edit'?'/api/agents/'+encodeURIComponent(agentId.value):'/api/agents/register',editor.value==='edit'?'PUT':'POST',payload);editor.value=undefined;await load()
},'已保存 Agent') }
function remove(a:Agent){if(confirm('删除 Agent「'+a.name+'」的注册信息？')) void act.run(async()=>{await write('/api/agents/'+encodeURIComponent(a.agent_id),'DELETE');await load()},'已删除 Agent')}
function probe(a:Agent){void act.run(async()=>{const r=await write<{probe_message?:string}>('/api/agents/'+encodeURIComponent(a.agent_id)+'/probe','POST',{});await load(); if(r.probe_message) act.feedback.value=r.probe_message })}
onMounted(load)
</script>
<template><header class="feature-header"><div class="compact"><h1>Agent 目录</h1><small v-if="data" class="meta">{{ data.length }} 个 Agent · {{ data.filter(a=>a.online).length }} 个在线 · {{ connected ? '实时更新' : '连接中' }}</small></div><button class="button primary" @click="edit()">注册 Agent</button></header>
  <div class="feature-stack"><p class="error" v-if="act.error.value" role="alert">{{ act.error.value }}</p><p class="feedback" v-if="act.feedback.value" role="status">{{ act.feedback.value }}</p>
    <form v-if="editor" class="panel feature-stack" @submit.prevent="save"><h2>{{ editor==='edit' ? '编辑 Agent' : '注册 Agent' }}</h2><div class="columns">
      <label class="field">标识<input v-model.trim="agentId" :readonly="editor==='edit'" required maxlength="64"></label><label class="field">名称<input v-model.trim="name" required maxlength="100"></label>
      <label class="field">模型<input v-model="model" maxlength="100"></label><label class="field">角色（逗号分隔）<input v-model="roles"></label>
    </div><label class="field">能力配置（JSON 数组）<textarea v-model="caps" rows="2" required/></label><label class="field">CLI 命令模板<input v-model="cli" :placeholder="editor==='edit' ? '留空保留当前配置' : ''" maxlength="500"></label><label v-if="editor==='edit'"><input type="checkbox" v-model="enabled"> 允许分派任务</label>
      <div class="actions"><button class="button primary" :disabled="act.pending.value">保存 Agent</button><button class="button" type="button" @click="editor=undefined">取消</button></div></form>
    <section class="panel feature-stack"><div class="toolbar"><input type="search" v-model="search" placeholder="搜索名称、标识或模型" aria-label="搜索 Agent"><select v-model="state" aria-label="在线状态"><option value="">全部状态</option><option value="online">在线</option><option value="offline">离线</option></select><button class="button" @click="load">刷新</button></div>
      <p v-if="error" class="error" role="alert">{{ error }}</p><p v-else-if="loading" class="empty">正在加载 Agent…</p><p v-else-if="!visible.length" class="empty">暂无符合条件的 Agent。</p>
      <article class="entry" v-for="a in visible" :key="a.id"><div class="row-head"><strong>{{ a.name }}</strong><span class="pill" :class="{act:a.online}">{{ a.online?'在线':'离线' }}{{ a.enabled?'':' · 已停用' }}</span></div><p class="meta">{{ a.agent_id }} · {{ a.model || '未绑定模型' }} · 上次心跳 {{ date(a.last_heartbeat) }}</p><div class="actions"><span v-for="t in tags(a.roles)" :key="t" class="pill">{{ t }}</span><span v-for="c in tags(a.capabilities)" :key="c" class="pill">{{ c }}</span></div>
        <div class="actions"><button class="button" @click="edit(a)">编辑</button><button class="button" @click="probe(a)">检查配置</button><button class="button danger" @click="remove(a)">删除</button></div>
      </article></section></div></template>
