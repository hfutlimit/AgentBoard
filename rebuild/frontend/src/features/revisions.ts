import { api } from '../api'

export interface RevisionSummary {
  id: number
  revision_number: number
  author: string
  created_at: string
  change_note: string
  restored_from_revision: number | null
}

export interface Snapshot extends RevisionSummary {
  title: string
  content: string
}

export function getSnapshot(documentId: number, revision: number, signal?: AbortSignal) {
  return api<Snapshot>('/api/documents/' + documentId + '/revisions/' + revision, { signal })
}
