import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { RoomTyping, type TypingEvent } from './typing'

beforeEach(() => vi.useFakeTimers())
afterEach(() => vi.useRealTimers())
const event = (overrides: Partial<TypingEvent> = {}): TypingEvent => ({ roomId: 'room', userId: 'other', username: 'Alice', isTyping: true, expiresInMilliseconds: 5000, revision: '1', ...overrides })

it('throttles edits, debounces stop and isolates send failures', async () => {
  const send = vi.fn(async () => { throw new Error('offline') })
  const typing = new RoomTyping('room', 'self', send, vi.fn())
  typing.setReady(true)
  for (let i = 0; i < 20; i++) typing.edit('hello')
  await vi.advanceTimersByTimeAsync(1000)
  expect(send.mock.calls).toEqual([[true]])
  typing.edit('hello again')
  await vi.advanceTimersByTimeAsync(1500)
  expect(send.mock.calls).toEqual([[true], [true], [false]])
  typing.dispose()
})

it('expires indicators, ignores self/other rooms, duplicate and older events', async () => {
  const changed = vi.fn()
  const typing = new RoomTyping('room', 'self', vi.fn(), changed)
  typing.setReady(true)
  typing.event(event({ userId: 'self' })); typing.event(event({ roomId: 'elsewhere' }))
  expect(changed).not.toHaveBeenCalled()
  typing.event(event())
  expect(changed).toHaveBeenLastCalledWith(['Alice'])
  await vi.advanceTimersByTimeAsync(4000)
  typing.event(event()) // A duplicate must not renew the lease.
  await vi.advanceTimersByTimeAsync(1000)
  expect(changed).toHaveBeenLastCalledWith([])
  typing.event(event({ revision: '3' }))
  typing.event(event({ revision: '2', isTyping: false }))
  expect(changed).toHaveBeenLastCalledWith(['Alice'])
  typing.setReady(false)
  expect(changed).toHaveBeenLastCalledWith([])
  typing.dispose()
})

it('stops on send and cancels timers and queued updates on room disposal', async () => {
  const send = vi.fn(async () => {})
  const typing = new RoomTyping('room', 'self', send, vi.fn())
  typing.setReady(true); typing.edit('text')
  await vi.advanceTimersByTimeAsync(0)
  typing.stop()
  await vi.advanceTimersByTimeAsync(0)
  expect(send.mock.calls).toEqual([[true], [false]])
  typing.edit('new'); typing.dispose()
  await vi.advanceTimersByTimeAsync(10000)
  expect(send).toHaveBeenCalledTimes(2)
})

it('does not replay queued typing from a disconnected transport after reconnect', async () => {
  let finish: (() => void) | undefined
  const send = vi.fn<(value: boolean) => Promise<void>>().mockImplementationOnce(() => new Promise(resolve => { finish = resolve })).mockResolvedValue(undefined)
  const typing = new RoomTyping('room', 'self', send, vi.fn())
  typing.setReady(true); typing.edit('first')
  await vi.advanceTimersByTimeAsync(1000)
  typing.edit('queued before disconnect')
  typing.setReady(false); typing.setReady(true)
  finish!()
  await vi.advanceTimersByTimeAsync(0)
  expect(send).toHaveBeenCalledTimes(1)
  typing.edit('fresh input')
  await vi.advanceTimersByTimeAsync(0)
  expect(send).toHaveBeenCalledTimes(2)
  typing.dispose()
})
