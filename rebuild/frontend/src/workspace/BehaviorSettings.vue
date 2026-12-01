<script setup lang="ts">
import { ref, watch } from 'vue'
import { api } from '../api'
import { displayError, useResource, write } from './board'
const props=defineProps<{project:number;editable:boolean}>()
const work=ref('implementation'), busy=ref(false), result=ref(''), problem=ref(''), preview=ref('')
const groups=['preparation','collaboration','learning'] as const
type Group=typeof groups[number]
type Config=Record<Group,Record<string,boolean>> & {additional_instructions?:string|null;document_sources?:unknown[]}
const groupNames={preparation:'执行准备',collaboration:'协作记录',learning:'纠错学习'}
const flags:Record<string,string>={sync_code:'同步代码',checkout_branch:'切换关联分支',inspect_code:'审查本地代码',read_documents:'阅读关联文档',load_memory:'加载项目经验',read_comments:'阅读历史评论',leave_summary:'记录工作总结',reply_to_review:'回复评审意见',accepted_correction:'采纳纠错经验',judgment_reversal:'记录误判与更正',qa_defect:'沉淀测试缺陷'}
const types={proposal_clarify:'需求澄清',proposal_convert:'工单转化',design:'技术设计',design_review:'设计评审',implementation:'代码实现',implementation_review:'代码评审',qa:'质量验收',qa_review:'验收评审',review:'通用评审'}
const path=()=>`/api/projects/${props.project}/behavior?work_type=${encodeURIComponent(work.value)}`
const {data,loading,error,reload}=useResource(()=>work.value,async signal=>api<Config>(path(),{signal}))
const draft=ref<Config>()
watch(data,c=>{preview.value='';problem.value='';result.value='';draft.value=c ? {preparation:{...c.preparation},collaboration:{...c.collaboration},learning:{...c.learning},document_sources:c.document_sources,additional_instructions:c.additional_instructions} : undefined})
async function apply(mode:'save'|'reset'|'preview'){
  if(busy.value||!draft.value)return
  if(mode==='reset'&&!window.confirm('恢复此环节的默认配置？'))return
  busy.value=true;result.value='';problem.value=''
  try{if(mode==='preview'){
    const response=await write<{rendered_prompt:string}>(`/api/projects/${props.project}/agents/behavior/preview`,'POST',{work_type:work.value,payload:draft.value});preview.value=response.rendered_prompt
  }else{await write(path(),mode==='save'?'PUT':'DELETE',mode==='save'?draft.value:undefined);await reload();result.value=mode==='save'?'配置已保存':'已恢复默认配置'}}
  catch(e){problem.value=displayError(e)}finally{busy.value=false}
}
</script>
<template><section class="panel"><label>生效环节<select v-model="work" :disabled="busy"><option v-for="(name,key) in types" :key="key" :value="key">{{ name }}</option></select></label>
 <p v-if="loading" role="status">正在加载行为配置…</p><p v-if="error || problem" class="error" role="alert">{{ error || problem }} <button v-if="error" @click="reload">重试</button></p>
 <form v-if="draft" @submit.prevent="apply('save')"><fieldset :disabled="busy || !editable"><div v-for="g in groups" :key="g"><h3>{{ groupNames[g] }}</h3><label v-for="(_,key) in draft[g]" :key="key" class="checkbox"><input type="checkbox" v-model="draft[g][key]">{{ flags[key] || key }}</label></div><label>附加指令<textarea v-model="draft.additional_instructions" rows="4"></textarea></label></fieldset><div class="inline"><button v-if="editable" class="primary" :disabled="busy">保存配置</button><button type="button" :disabled="busy" @click="apply('preview')">预览指令</button><button v-if="editable" type="button" :disabled="busy" @click="apply('reset')">恢复默认</button></div></form>
 <p v-if="result" class="notice" role="status">{{ result }}</p><pre v-if="preview" class="spec">{{ preview }}</pre></section></template>
