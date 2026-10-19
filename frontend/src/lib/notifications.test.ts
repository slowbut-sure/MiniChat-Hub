import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { Notifications, emptyNotifications } from './notifications'
import { clearSession, startSession } from './session'
import type { Notification } from './types'

const fetchMock = vi.fn<typeof fetch>()
const item: Notification = { id: 'n1', roomId: 'r1', messageId: 'm1', type: 'mention', createdAtUtc: '2026-10-19T00:00:00Z', readAtUtc: null, preview: 'hello' }
const json = (value: unknown) => new Response(JSON.stringify(value))
const page = (items: Notification[]) => ({ items, nextCursor: null, hasMore: false })
const settle = async () => { for (let i = 0; i < 150; i++) await Promise.resolve() }
const stores: Notifications[] = []
function create() {
  let state = emptyNotifications
  const store = new Notifications(value => { state = value }); stores.push(store)
  return { store, state: () => state }
}
beforeEach(() => {
  startSession({ user: { id: 'me', username: 'me' }, accessToken: 'unit', expiresAtUtc: new Date(Date.now() + 60_000).toISOString() })
  vi.stubGlobal('fetch', fetchMock); fetchMock.mockReset()
})
afterEach(() => { stores.splice(0).forEach(store => store.dispose()); clearSession(); vi.unstubAllGlobals() })

it('reconciles an event racing initial HTTP and deduplicates without arithmetic on the badge', async () => {
  const result = create()
  let finish: ((value: Response) => void) | undefined
  fetchMock.mockImplementationOnce(() => new Promise(resolve => { finish = resolve }))
  result.store.refresh()
  result.store.created(item); result.store.created(item)
  fetchMock.mockResolvedValueOnce(json({ count: 0 })) // old count snapshot must be discarded
    .mockResolvedValueOnce(json(page([item]))).mockResolvedValueOnce(json({ count: 1 }))
  finish!(json(page([]))); await settle()
  expect(result.state().items).toEqual([item]); expect(result.state().count).toBe(1)
  expect(fetchMock).toHaveBeenCalledTimes(4)
})

it('synchronizes a read from another tab even when its created event arrives later', async () => {
  const result = create()
  const readAtUtc = '2026-10-19T00:01:00Z'
  fetchMock.mockImplementation(async input => json(String(input).endsWith('unread-count') ? { count: 0 } : page([{ ...item, readAtUtc }])))
  result.store.changed({ notificationId: item.id, readAtUtc })
  result.store.created(item); await settle()
  expect(result.state().items[0].readAtUtc).toBe(readAtUtc)
  expect(result.state().count).toBe(0)
})

it('performs read/read-all via REST and reconciles concurrent arrivals instead of marking everything locally', async () => {
  const result = create()
  const readAtUtc = '2026-10-19T00:01:00Z'
  let read = false
  const newest = { ...item, id: 'n2' }
  fetchMock.mockImplementation(async (input, options) => {
    if (options?.method === 'PUT') { read = true; return new Response(null, { status: 204 }) }
    return json(String(input).endsWith('unread-count') ? { count: read ? 1 : 2 } : page([newest, { ...item, readAtUtc: read ? readAtUtc : null }]))
  })
  result.store.refresh(); await settle()
  await result.store.mark(item.id); await settle()
  expect(fetchMock).toHaveBeenCalledWith('/api/notifications/n1/read', expect.objectContaining({ method: 'PUT' }))
  await result.store.mark(); await settle()
  expect(fetchMock).toHaveBeenCalledWith('/api/notifications/read-all', expect.objectContaining({ method: 'PUT' }))
  expect(result.state().count).toBe(1)
  expect(result.state().items[0].readAtUtc).toBeNull()
})

it('refreshes loaded pages on reconnect and drops preview immediately on revocation', async () => {
  const result = create()
  const first = Array.from({ length: 20 }, (_, index) => ({ ...item, id: `n${index}` }))
  fetchMock.mockImplementation(async input => {
    const url = String(input)
    return json(url.endsWith('unread-count') ? { count: 21 } : url.includes('cursor=') ? page([{ ...item, id: 'older' }]) : { items: first, nextCursor: 'next', hasMore: true })
  })
  result.store.refresh(); await settle(); result.store.more(); await settle()
  expect(result.state().items).toHaveLength(21)
  fetchMock.mockImplementation(async input => json(String(input).endsWith('unread-count') ? { count: 0 } : page(first.map(value => ({ ...value, readAtUtc: '2026-10-19T01:00:00Z', preview: null })))))
  result.store.revoked('r1')
  expect(result.state().items.every(value => value.preview === null)).toBe(true)
  result.store.refresh(); await settle()
  expect(result.state().count).toBe(0)
})
