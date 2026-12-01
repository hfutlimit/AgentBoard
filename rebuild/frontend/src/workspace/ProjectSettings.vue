<script setup lang="ts">
import { computed, ref } from 'vue'
import { api, profile } from '../api'
import {
  displayError,
  items,
  label,
  projectMembers,
  useResource,
  write,
  type Member,
  type Project,
  type Schedule
} from './board'
import BehaviorSettings from './BehaviorSettings.vue'
import ProjectFiles from './ProjectFiles.vue'
const props = defineProps<{ project: Project; section: string }>()
const emit = defineEmits<{ changed: [] }>()
const base = '/api/projects/' + props.project.id,
  tab = ref(props.section === 'members' ? 'members' : 'basic')
const title = ref(props.project.name),
  key = ref(props.project.key || ''),
  description = ref(props.project.description || '')
const privateProject = ref(props.project.is_private ?? null)
const username = ref(''),
  role = ref('member'),
  scheduleTitle = ref(''),
  cron = ref(''),
  scheduleType = ref('cron'),
  agent = ref('')
const busy = ref(false),
  message = ref(''),
  failure = ref(''),
  selectedSchedule = ref<number>(),
  taskId = ref<number>()
interface Agent {
  id: number
  agent_id: string
  name?: string
  online?: boolean
  user_id?: number
}
interface Run {
  id: number
  status: string
  summary?: string
  task_id?: number
  output?: string
}
interface Settings {
  members?: Member[]
  schedules?: Schedule[]
  agents?: Agent[]
}
const {
  data: membership,
  error: memberError,
  reload: reloadMembers
} = useResource(
  () => base,
  (signal) => projectMembers(props.project.id, signal)
)
const memberQuery = ref('')
const shownMembers = computed(() =>
  (membership.value || []).filter((m) =>
    (m.username + ' #' + m.user_id)
      .toLocaleLowerCase()
      .includes(memberQuery.value.trim().toLocaleLowerCase())
  )
)
const owners = computed(() => (membership.value || []).filter((m) => m.role === 'owner').length)
const permitted = computed(
  () =>
    !!(
      profile.value?.is_admin ||
      props.project.membership_role === 'owner' ||
      membership.value?.some((m) => m.user_id === profile.value?.id && m.role === 'owner')
    )
)
const { data, loading, error, reload } = useResource<Settings>(
  () => tab.value,
  async (signal) => {
    selectedSchedule.value = undefined
    message.value = ''
    failure.value = ''
    if (tab.value === 'schedules')
      return {
        schedules: items(
          await api<Schedule[] | { items: Schedule[] }>(base + '/schedules', { signal })
        )
      }
    if (tab.value === 'agents')
      return { agents: items(await api<Agent[] | { items: Agent[] }>('/api/agents', { signal })) }
    return {}
  }
)
const {
  data: runs,
  error: runsError,
  reload: reloadRuns
} = useResource(
  () => String(selectedSchedule.value),
  async (signal) =>
    selectedSchedule.value
      ? items(
          await api<Run[] | { items: Run[] }>(`/api/schedules/${selectedSchedule.value}/runs`, {
            signal
          })
        )
      : []
)
async function act(fn: () => Promise<unknown>, result: string) {
  if (busy.value) return
  busy.value = true
  failure.value = ''
  message.value = ''
  try {
    await fn()
    message.value = result
  } catch (e) {
    failure.value = displayError(e)
  } finally {
    busy.value = false
  }
}
function save() {
  return act(async () => {
    const visibility =
      privateProject.value !== null && privateProject.value !== props.project.is_private
        ? { is_private: privateProject.value }
        : {}
    await write(base, 'PATCH', {
      name: title.value.trim(),
      key: key.value.trim(),
      description: description.value,
      ...visibility
    })
    emit('changed')
  }, '项目已保存')
}
function archive() {
  const restore = props.project.is_archived
  if (window.confirm(restore ? '恢复此项目？' : '归档此项目？之后可从归档列表恢复。'))
    void act(async () => {
      await write(base + (restore ? '/unarchive' : '/archive'), 'POST')
      emit('changed')
    }, '已更新')
}
function addMember() {
  return act(async () => {
    await write(base + '/members', 'POST', { username: username.value.trim(), role: role.value })
    username.value = ''
    await reloadMembers()
  }, '成员已添加')
}
function memberAction(m: Member, remove = false) {
  if (remove && !window.confirm('从项目中移除 ' + (m.username || m.user_id) + '？')) return
  void act(async () => {
    await write(
      base + '/members/' + m.user_id,
      remove ? 'DELETE' : 'PATCH',
      remove ? undefined : { role: m.role === 'owner' ? 'member' : 'owner' }
    )
    await reloadMembers()
  }, '成员已更新')
}
function addSchedule() {
  return act(async () => {
    await write(base + '/schedules', 'POST', {
      title: scheduleTitle.value.trim(),
      schedule_type: scheduleType.value,
      cron_expr: scheduleType.value === 'cron' ? cron.value : undefined,
      agent: agent.value || undefined
    })
    scheduleTitle.value = ''
    await reload()
  }, '计划已创建')
}
function updateSchedule(s: Schedule, remove = false) {
  if (remove && !window.confirm('删除计划“' + s.title + '”？')) return
  void act(async () => {
    await write(
      '/api/schedules/' + s.id,
      remove ? 'DELETE' : 'PATCH',
      remove ? undefined : { enabled: !s.enabled }
    )
    await reload()
  }, '计划已更新')
}
</script>
<template>
  <section class="wcontent">
    <header class="head">
      <h2>{{ section === 'members' ? '成员与 Agents' : '项目设置' }}</h2>
    </header>
    <div class="segmented">
      <button
        v-for="(name, k) in section === 'members'
          ? { members: '项目成员', agents: '已注册 Agents' }
          : {
              basic: '基本信息',
              members: '成员管理',
              schedules: '自动化计划',
              behavior: 'Agent 行为',
              export: '数据导入导出'
            }"
        :key="k"
        :class="{ chosen: tab === k }"
        @click="tab = k"
      >
        {{ name }}
      </button>
    </div>
    <p v-if="failure" role="alert" class="error">{{ failure }}</p>
    <p v-if="message" role="status" class="notice">{{ message }}</p>
    <p v-if="error" role="alert" class="error">
      {{ error }}
      <button @click="reload">重试</button>
    </p>
    <p v-if="loading" role="status">正在加载…</p>
    <section v-else-if="tab === 'basic'" class="panel">
      <form @submit.prevent="save">
        <fieldset :disabled="!permitted || busy">
          <label>
            项目名称
            <input v-model="title" required maxlength="200" />
          </label>
          <label>
            项目短码
            <input v-model="key" maxlength="20" />
          </label>
          <label>
            项目描述
            <textarea v-model="description" rows="4"></textarea>
          </label>
          <label>
            项目可见性
            <select v-model="privateProject">
              <option v-if="privateProject === null" :value="null" disabled>未指定</option>
              <option :value="true">邀请制</option>
              <option :value="false">公开</option>
            </select>
          </label>
          <button v-if="permitted" class="primary" :disabled="!title.trim()">保存设置</button>
        </fieldset>
      </form>
      <button v-if="permitted" @click="archive" :disabled="busy">
        {{ project.is_archived ? '恢复项目' : '归档项目' }}
      </button>
      <p v-if="memberError" class="error" role="alert">
        {{ memberError }}
        <button @click="reloadMembers">重试</button>
      </p>
    </section>
    <section v-else-if="tab === 'members'" class="panel">
      <p v-if="memberError" role="alert" class="error">
        {{ memberError }}
        <button @click="reloadMembers">重试</button>
      </p>
      <p v-else-if="!membership" role="status">正在加载成员…</p>
      <p v-else-if="!membership.length" class="muted">暂无成员。</p>
      <label v-if="membership?.length" class="member-search">
        查找成员
        <input type="search" v-model="memberQuery" placeholder="用户名或编号" />
      </label>
      <p v-if="membership?.length && !shownMembers.length" class="muted">没有匹配的成员。</p>
      <div v-for="m in shownMembers" :key="m.user_id" class="line">
        <strong>
          {{ m.username || '#' + m.user_id }}
          <small v-if="m.user_id === profile?.id">（我）</small>
        </strong>
        <span class="status">{{ m.role === 'owner' ? '负责人' : '成员' }}</span>
        <div v-if="permitted" class="inline">
          <small v-if="m.role === 'owner' && owners === 1">唯一负责人</small>
          <template v-else>
            <button :disabled="busy" @click="memberAction(m)">
              {{ m.role === 'owner' ? '设为成员' : '设为负责人' }}
            </button>
            <button :disabled="busy" @click="memberAction(m, true)">移除</button>
          </template>
        </div>
      </div>
      <form v-if="permitted" @submit.prevent="addMember">
        <h3>邀请成员</h3>
        <div class="fieldgrid">
          <label>
            用户名
            <input v-model="username" required autocomplete="off" />
          </label>
          <label>
            项目角色
            <select v-model="role">
              <option value="member">成员</option>
              <option value="owner">负责人</option>
            </select>
          </label>
        </div>
        <button class="primary" :disabled="busy || !username.trim()">添加成员</button>
      </form>
    </section>
    <section v-else-if="tab === 'agents' && data?.agents" class="panel">
      <p v-if="!data.agents.length" class="muted">尚无已注册 Agent。</p>
      <div v-for="a in data.agents" :key="a.id" class="line">
        <strong>{{ a.name || a.agent_id }}</strong>
        <code>{{ a.agent_id }}</code>
        <span :class="['status', a.online ? 'done' : '']">{{ a.online ? '在线' : '离线' }}</span>
      </div>
    </section>
    <section v-else-if="tab === 'schedules' && data?.schedules" class="panel">
      <p v-if="!data.schedules.length" class="muted">暂无计划。</p>
      <div v-for="s in data.schedules" :key="s.id" class="line">
        <strong>{{ s.title }}</strong>
        <small>{{ s.cron_expr || s.schedule_type }}</small>
        <button @click="selectedSchedule = s.id">执行记录</button>
        <button v-if="permitted" :disabled="busy" @click="updateSchedule(s)">
          {{ s.enabled ? '暂停' : '启用' }}
        </button>
        <button v-if="permitted" :disabled="busy" @click="updateSchedule(s, true)">删除</button>
      </div>
      <div v-if="selectedSchedule" class="subsection">
        <h3>计划 #{{ selectedSchedule }} 执行记录</h3>
        <p v-if="runsError" role="alert" class="error">{{ runsError }}</p>
        <p v-else-if="runs && !runs.length">尚无执行记录。</p>
        <details v-for="r in runs" :key="r.id">
          <summary>#{{ r.id }} · {{ label(r.status) }}</summary>
          <p class="multiline">{{ r.output || r.summary }}</p>
        </details>
        <form
          v-if="permitted"
          @submit.prevent="
            act(async () => {
              await write('/api/schedules/' + selectedSchedule + '/runs', 'POST', {
                task_id: taskId
              })
              await reloadRuns()
            }, '任务已提交')
          "
        >
          <label>
            执行任务编号
            <input type="number" min="1" required v-model.number="taskId" />
          </label>
          <button :disabled="busy">运行任务</button>
        </form>
      </div>
      <form v-if="permitted" @submit.prevent="addSchedule">
        <h3>创建计划</h3>
        <label>
          计划名称
          <input v-model="scheduleTitle" required />
        </label>
        <div class="fieldgrid">
          <label>
            触发方式
            <select v-model="scheduleType">
              <option value="cron">定时</option>
              <option value="once">单次</option>
            </select>
          </label>
          <label v-if="scheduleType === 'cron'">
            Cron 表达式
            <input v-model="cron" placeholder="0 9 * * *" required />
          </label>
          <label>
            绑定 Agent
            <input v-model="agent" />
          </label>
        </div>
        <button class="primary" :disabled="busy || !scheduleTitle.trim()">创建计划</button>
      </form>
    </section>
    <BehaviorSettings v-else-if="tab === 'behavior'" :project="project.id" :editable="permitted" />
    <ProjectFiles
      v-else-if="tab === 'export'"
      :project="project.id"
      :editable="permitted || !!membership?.some((m) => m.user_id === profile?.id)"
    />
  </section>
</template>
