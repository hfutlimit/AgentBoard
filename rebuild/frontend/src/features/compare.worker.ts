import { buildRevisionDiff } from '../../../../src/frontend/src/app/shared/utils/revision-diff'

self.onmessage = (event: MessageEvent<{ before: string; after: string }>) => {
  self.postMessage(buildRevisionDiff(event.data.before, event.data.after))
}
