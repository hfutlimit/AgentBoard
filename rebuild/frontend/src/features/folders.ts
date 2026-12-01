import type { Folder } from './support'

export interface FolderLine extends Folder {
  depth: number
  path: string
  parents: number[]
  hasChildren: boolean
}

export function flattenFolders(items: Folder[]): FolderLine[] {
  const children = new Map<number | null, Folder[]>()
  for (const row of items) {
    const siblings = children.get(row.parent_id) ?? []
    siblings.push(row)
    children.set(row.parent_id, siblings)
  }
  const ordered: FolderLine[] = []
  const seen = new Set<number>()
  function walk(row: Folder, path: string[], parents: number[]) {
    if (seen.has(row.id)) return
    seen.add(row.id)
    const next = [...path, row.name],
      nested = children.get(row.id) ?? []
    ordered.push({
      ...row,
      depth: parents.length,
      path: next.join(' / '),
      parents,
      hasChildren: nested.length > 0
    })
    for (const child of nested) walk(child, next, [...parents, row.id])
  }
  for (const root of children.get(null) ?? []) walk(root, [], [])
  for (const orphan of items) if (!seen.has(orphan.id)) walk(orphan, [], [])
  return ordered
}
