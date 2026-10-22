import { afterEach, expect, it, vi } from 'vitest'
import { ChatConnection } from './realtime'
import { clearSession, startSession } from './session'
import type { Message, Session } from './types'

const fake = vi.hoisted(() => ({
  state: 'Disconnected',
  handlers: new Map<string, (payload: unknown) => void>(),
  reconnecting: () => {}, reconnected: () => {},
  token: (): string => '',
  start: vi.fn(async () => {}), stop: vi.fn(async () => {}), invoke: vi.fn<(method: string, room: string) => Promise<{ success: boolean; error: null }>>(async () => ({ success: true, error: null })),
}))
vi.mock('@microsoft/signalr', () => ({
  HubConnectionState: { Connected: 'Connected', Disconnected: 'Disconnected' }, LogLevel: { None: 6 },
  HubConnectionBuilder: class {
    withUrl(_url: string, options: { accessTokenFactory: () => string }) { fake.token = options.accessTokenFactory; return this }
    configureLogging() { return this }
    withAutomaticReconnect() { return this }
    build() { return {
      get state() { return fake.state },
      start: async () => { expect(fake.handlers.has('MessageCreated')).toBe(true); await fake.start(); fake.state = 'Connected' },
      stop: async () => { await fake.stop(); fake.state = 'Disconnected' },
      invoke: fake.invoke,
      on: (name: string, callback: (payload: unknown) => void) => { expect(fake.handlers.has(name)).toBe(false); fake.handlers.set(name, callback) },
      off: (name: string) => fake.handlers.delete(name),
      onreconnecting: (callback: () => void) => { fake.reconnecting = callback },
      onreconnected: (callback: () => void) => { fake.reconnected = callback },
      onclose: () => {},
    } }
  },
}))
const session = (): Session => ({ user: { id: 'me', username: 'me' }, accessToken: 'unit-token', expiresAtUtc: new Date(Date.now() + 60_000).toISOString() })
const settle = async () => { for (let i = 0; i < 20; i++) await Promise.resolve() }

it('deduplicates durable events across reconnect and ignores unsupported versions', async () => {
  const owner = session(); startSession(owner)
  const connection = new ChatConnection(owner)
  connection.acquire(); connection.room('a'); await settle()
  const message = vi.fn(), created = vi.fn(), read = vi.fn()
  connection.onMessage(message); connection.onNotification(created); connection.onNotificationRead(read)
  const payload = { eventId: 'event-message', version: 1, roomId: 'a', id: 'message-1' }
  fake.handlers.get('MessageCreated')!(payload)
  fake.reconnecting(); fake.reconnected(); await settle()
  fake.handlers.get('MessageCreated')!(payload)
  fake.handlers.get('MessageCreated')!({ ...payload, eventId: 'future', version: 2 })
  for (let attempt = 0; attempt < 2; attempt++) {
    fake.handlers.get('NotificationCreated')!({ eventId: 'created', version: 1, id: 'notification-1' })
    fake.handlers.get('NotificationRead')!({ eventId: 'read', version: 1, notificationId: 'notification-1' })
  }
  expect(message).toHaveBeenCalledTimes(1)
  expect(created).toHaveBeenCalledTimes(1)
  expect(read).toHaveBeenCalledTimes(1)
})
afterEach(async () => { clearSession(); await settle(); fake.handlers.clear(); fake.state = 'Disconnected'; vi.clearAllMocks(); fake.start.mockReset(); vi.useRealTimers() })

it('does not poison the next login when transport stop rejects during logout', async () => {
  const owner = session(); startSession(owner)
  const first = new ChatConnection(owner)
  first.acquire(); await settle()
  fake.stop.mockRejectedValueOnce(new Error('transport already failed'))
  clearSession(); await settle()
  expect(fake.handlers.size).toBe(0)
  expect(first.getSnapshot()).toBe('Disconnected')
  fake.state = 'Disconnected' // The replacement transport starts disconnected.
  const next = session(); startSession(next)
  const replacement = new ChatConnection(next)
  replacement.acquire(); await settle()
  expect(fake.start).toHaveBeenCalledTimes(2)
  expect(replacement.getSnapshot()).toBe('Connected')
})

it('bounds initial-start backoff, prevents parallel loops and permits a manual retry', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
  const owner = session(); startSession(owner)
  fake.start.mockRejectedValue(new Error('offline'))
  const connection = new ChatConnection(owner)
  connection.acquire(); await settle()
  void connection.start(); void connection.start()
  expect(fake.start).toHaveBeenCalledTimes(1)
  for (const delay of [1000, 2000, 5000, 10000]) { await vi.advanceTimersByTimeAsync(delay); await settle() }
  expect(fake.start).toHaveBeenCalledTimes(5)
  expect(connection.getSnapshot()).toBe('Disconnected')
  fake.start.mockResolvedValue(undefined)
  await connection.start()
  expect(fake.start).toHaveBeenCalledTimes(6)
  expect(fake.handlers.size).toBe(7)
})

it('cancels scheduled retries and removes handlers when the token expires offline', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
  const owner = { ...session(), expiresAtUtc: new Date(Date.now() + 500).toISOString() }; startSession(owner)
  fake.start.mockRejectedValue(new Error('offline'))
  const connection = new ChatConnection(owner)
  connection.acquire(); await settle()
  await vi.advanceTimersByTimeAsync(20_000); await settle()
  expect(fake.start).toHaveBeenCalledTimes(1)
  expect(fake.handlers.size).toBe(0)
  expect(connection.getSnapshot()).toBe('Disconnected')
})

it('ignores an old connection subscription ack when the selected room changes during reconnect', async () => {
  const owner = session(); startSession(owner)
  const connection = new ChatConnection(owner)
  connection.acquire(); await settle()
  let acknowledge: ((value: { success: boolean; error: null }) => void) | undefined
  fake.invoke.mockImplementationOnce(() => new Promise(resolve => { acknowledge = resolve }))
  const firstReady = vi.fn()
  const release = connection.room('a', firstReady); await settle()
  expect(firstReady).not.toHaveBeenCalledWith(true)
  fake.state = 'Reconnecting'; fake.reconnecting()
  release()
  const nextReady = vi.fn()
  connection.room('b', nextReady)
  fake.state = 'Connected'; fake.reconnected()
  acknowledge!({ success: true, error: null }); await settle()
  expect(firstReady).not.toHaveBeenCalledWith(true)
  expect(nextReady).toHaveBeenCalledWith(true)
  expect(fake.invoke).toHaveBeenLastCalledWith('SubscribeRoom', 'b')
  expect(fake.handlers.size).toBe(7)
})

it('settles StrictMode leases into one connection and stops/clears handlers on logout', async () => {
  const owner = session(); startSession(owner)
  const connection = new ChatConnection(owner)
  const release = connection.acquire(); release()
  const releaseAgain = connection.acquire()
  await settle()
  expect(fake.start).toHaveBeenCalledTimes(1)
  expect(fake.token()).toBe(owner.accessToken)
  expect(connection.getSnapshot()).toBe('Connected')
  clearSession(); await settle()
  expect(fake.stop).toHaveBeenCalledTimes(1)
  expect(fake.token()).toBe('')
  expect(fake.handlers.size).toBe(0)
  releaseAgain(); await settle()
  expect(fake.stop).toHaveBeenCalledTimes(1)
})

it('serializes room changes, filters messages and resubscribes only the active room on reconnect', async () => {
  const owner = session(); startSession(owner)
  const connection = new ChatConnection(owner)
  connection.acquire(); await settle()
  const old = connection.room('a'); await settle()
  old(); connection.room('b'); await settle()
  expect(fake.invoke.mock.calls).toEqual([['SubscribeRoom', 'a'], ['UnsubscribeRoom', 'a'], ['SubscribeRoom', 'b']])
  const received = vi.fn<(message: Message) => void>()
  connection.onMessage(received)
  fake.handlers.get('MessageCreated')!({ roomId: 'a' })
  fake.handlers.get('MessageCreated')!({ roomId: 'b' })
  expect(received).toHaveBeenCalledTimes(1)
  fake.reconnecting(); expect(connection.getSnapshot()).toBe('Reconnecting')
  fake.reconnected(); await settle()
  expect(fake.invoke).toHaveBeenLastCalledWith('SubscribeRoom', 'b')
  expect(fake.handlers.size).toBe(7)
  const revoked = vi.fn(); connection.onRevoked(revoked)
  fake.handlers.get('RoomAccessRevoked')!({ roomId: 'b' }); await settle()
  fake.handlers.get('MessageCreated')!({ roomId: 'b' })
  expect(received).toHaveBeenCalledTimes(1)
  expect(revoked).toHaveBeenCalledWith('b')
})
