import assert from 'node:assert/strict'
import test from 'node:test'
import 'fake-indexeddb/auto'

globalThis.window = new EventTarget()
globalThis.BroadcastChannel = undefined
Object.defineProperty(navigator, 'onLine', { value: true })
const { enqueue, flushQueue, listQueue, onDelivered } = await import('./src/shared/offlineQueue.ts')

test('replay preserves repeated updates, separate comments and account boundaries', async () => {
  for (const priority of ['high', 'low', 'high'])
    await enqueue('alice', '/api/tasks/7', 'PATCH', JSON.stringify({ priority }))
  for (let i = 0; i < 2; i++)
    await enqueue('alice', '/api/tasks/7/comments', 'POST', '{"content":"OK"}')
  await enqueue('bob', '/api/tasks/7', 'PATCH', '{"priority":"medium"}')
  const sent = []
  await flushQueue('alice', () => true, async row => {
    const body = JSON.parse(row.body)
    sent.push(body.priority ?? body.content)
  })
  assert.deepEqual(sent, ['high', 'low', 'high', 'OK', 'OK'])
  assert.equal((await listQueue('alice')).length, 0)
  assert.equal((await listQueue('bob')).length, 1)
})

test('comment receipts identify the submitted write and omit comment text', async () => {
  const receipts = []
  const stop = onDelivered(receipt => receipts.push(receipt))
  const path = '/api/documents/99/comments'
  const id = await enqueue('writer', path, 'POST', '{"content":"note"}')
  await flushQueue('writer', () => true, async () => ({ id: 321 }))
  stop()
  assert.deepEqual(receipts, [{ owner: 'writer', id, method: 'POST', path }])
})
