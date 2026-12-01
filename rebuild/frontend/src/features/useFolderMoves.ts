import { ref } from 'vue'
import type { Ref } from 'vue'
import { useAction, write } from './support'
import type { Folder, LibraryItem } from './support'
import { flattenFolders } from './folders'

type Move = { kind: 'document' | 'folder'; id: number; previous: number | null }
export function useFolderMoves(folders: Ref<Folder[] | undefined>, refresh: () => Promise<void>) {
  const moving = ref<Move>()
  const action = useAction()
  function start(event: DragEvent, move: Move) {
    if (!event.dataTransfer) return
    moving.value = move
    event.dataTransfer.effectAllowed = 'move'
    event.dataTransfer.setData('text/plain', String(move.id))
  }
  function startFolder(event: DragEvent, id: number) {
    const folder = folders.value?.find((f) => f.id === id)
    if (folder) start(event, { kind: 'folder', id, previous: folder.parent_id })
  }
  function startDocument(event: DragEvent, doc: LibraryItem) {
    start(event, { kind: 'document', id: doc.id, previous: doc.folder_id ?? null })
  }
  function drop(destination: number | null) {
    const source = moving.value
    moving.value = undefined
    if (!source || source.previous === destination) return
    void action.run(async () => {
      if (source.kind === 'folder') {
        const parent = flattenFolders(folders.value ?? []).find((f) => f.id === destination)
        if (destination === source.id || parent?.parents.includes(source.id))
          throw Error('文件夹不能移入自己或子文件夹。')
        await write('/api/document-folders/' + source.id, 'PATCH', { parent_id: destination })
      } else await write('/api/documents/' + source.id, 'PATCH', { folder_id: destination })
      await refresh()
    }, '已移动到目标目录')
  }
  return { moving, action, startFolder, startDocument, drop }
}
