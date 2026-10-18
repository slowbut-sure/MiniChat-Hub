import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { MessageSync } from './messageSync'
import { mergeMessages } from './messages'
import { clearSession, startSession } from './session'
import type { Message, MessagePage } from './types'

const fetchMock = vi.fn<typeof fetch>()
const message = (sequence: number): Message => ({ id: `id-${sequence}`, roomId: 'a', sender: { id: 'u', username: 'user' }, content: 'test', clientMessageId: `c-${sequence}`, sequence: String(sequence), createdAtUtc: '2026-10-19T00:00:00Z' })
const page = (sequences: number[], high: number, next: number | null = null): MessagePage => ({ items: sequences.map(message), highWatermarkSequence: String(high), hasMore: next !== null, nextAfterSequence: next === null ? null : String(next), nextBeforeSequence: null })
const json = (body: unknown) => new Response(JSON.stringify(body))
const settle = async () => { for (let i = 0; i < 100; i++) await Promise.resolve() }
const syncs: MessageSync[] = []
function create(roomId = 'a') {
  let messages: Message[] = []
  const state = vi.fn()
  const update = vi.fn((result: MessagePage) => { messages = mergeMessages(messages, result.items) })
  const sync = new MessageSync(roomId, { page: update, message: value => { messages = mergeMessages(messages, [value]) }, state })
  syncs.push(sync)
  return { sync, state, update, messages: () => messages }
}
beforeEach(() => {
  startSession({ user: { id: 'u', username: 'user' }, accessToken: 'test', expiresAtUtc: new Date(Date.now() + 60_000).toISOString() })
  vi.stubGlobal('fetch', fetchMock); fetchMock.mockReset()
})
afterEach(() => { syncs.splice(0).forEach(sync => sync.dispose()); clearSession(); vi.unstubAllGlobals() })

it('waits for subscription ack, merges an event during initial history and verifies its tail', async () => {
  const result = create()
  expect(fetchMock).not.toHaveBeenCalled()
  let resolve: ((response: Response) => void) | undefined
  fetchMock.mockImplementationOnce(() => new Promise(done => { resolve = done }))
  result.sync.setReady(true)
  result.sync.event(message(2))
  fetchMock.mockResolvedValueOnce(json(page([2], 2)))
  resolve!(json(page([1], 1))); await settle()
  expect(result.messages().map(item => item.sequence)).toEqual(['1', '2'])
  expect(fetchMock.mock.calls[1][0]).toContain('afterSequence=1')
})

it('uses a fixed snapshot over multiple pages; high out-of-order events never become the cursor', async () => {
  const result = create()
  fetchMock.mockResolvedValueOnce(json(page([1], 1)))
  result.sync.setReady(true); await settle()
  result.sync.setReady(false)
  result.sync.event(message(6)); result.sync.event(message(4)); result.sync.event(message(6))
  fetchMock.mockResolvedValueOnce(json(page([2, 3], 5, 3)))
    .mockResolvedValueOnce(json(page([4, 5], 5)))
    .mockResolvedValueOnce(json(page([6], 6)))
  result.sync.setReady(true); await settle()
  expect(fetchMock.mock.calls.slice(1).map(([url]) => url)).toEqual([
    '/api/rooms/a/messages?limit=50&afterSequence=1',
    '/api/rooms/a/messages?limit=50&afterSequence=3&throughSequence=5',
    '/api/rooms/a/messages?limit=50&afterSequence=5',
  ])
  expect(result.messages().map(item => item.sequence)).toEqual(['1', '2', '3', '4', '5', '6'])
})

it('keeps the verified cursor after a partial page failure, then deduplicates retry results', async () => {
  const result = create()
  fetchMock.mockResolvedValueOnce(json(page([1], 1)))
  result.sync.setReady(true); await settle(); result.sync.setReady(false)
  fetchMock.mockResolvedValueOnce(json(page([2], 3, 2))).mockRejectedValueOnce(new TypeError('offline'))
  result.sync.setReady(true); await settle()
  expect(result.state.mock.calls.at(-1)?.[1]).not.toBe('')
  fetchMock.mockResolvedValueOnce(json(page([2, 3], 3)))
  result.sync.retry(); result.sync.retry(); await settle()
  expect(fetchMock.mock.calls.at(-1)?.[0]).toContain('afterSequence=1')
  expect(result.messages()).toHaveLength(3)
})

it('cancels synchronization when switching rooms and ignores late responses', async () => {
  const old = create()
  let resolve: ((response: Response) => void) | undefined
  fetchMock.mockImplementationOnce(() => new Promise(done => { resolve = done }))
  old.sync.setReady(true)
  const signal = fetchMock.mock.calls[0][1]?.signal
  old.sync.dispose()
  const next = create('b')
  fetchMock.mockResolvedValueOnce(json(page([], 0)))
  next.sync.setReady(true); await settle()
  resolve!(json(page([1], 1))); await settle()
  expect(signal?.aborted).toBe(true)
  expect(old.update).not.toHaveBeenCalled()
  expect(next.messages()).toEqual([])
})
