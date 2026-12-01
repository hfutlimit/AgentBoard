import { onScopeDispose, watch, type Ref } from 'vue'
import type { HubConnection } from '@microsoft/signalr'

export function useProposalEvents(
  projectId: Ref<number | undefined>,
  proposalId: number,
  onQuestions: () => void
) {
  let connection: HubConnection | undefined
  const stop = watch(
    projectId,
    async (project, _old, cleanup) => {
      if (!project) return
      let active = true
      let local: HubConnection | undefined
      cleanup(() => {
        active = false
        if (connection === local) connection = undefined
        if (local) void local.stop()
      })
      const { HubConnectionBuilder, LogLevel } = await import('@microsoft/signalr')
      if (!active) return
      local = new HubConnectionBuilder()
        .withUrl('/hubs/proposals', {
          accessTokenFactory: () => localStorage.getItem('agentboard_token') ?? ''
        })
        .withAutomaticReconnect([0, 1000, 3000, 10000])
        .configureLogging(LogLevel.None)
        .build()
      connection = local
      const join = async () => {
        if (active && local) await local.invoke('JoinProject', project)
      }
      local.on('ProposalQuestionRaised', (event: { proposal_id: number }) => {
        if (active && event.proposal_id === proposalId) onQuestions()
      })
      local.onreconnected(() => {
        void join().catch(() => {})
      })
      // The detail also refreshes pending work periodically while a connection is offline.
      try {
        await local.start()
        await join()
      } catch {
        if (!active) await local.stop()
      }
    },
    { immediate: true }
  )
  onScopeDispose(stop)
}
