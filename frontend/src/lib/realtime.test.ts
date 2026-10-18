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
afterEach(async () => { clearSession(); await settle(); fake.handlers.clear(); fake.state = 'Disconnected'; vi.clearAllMocks() })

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
  const revoked = vi.fn(); connection.onRevoked(revoked)
  fake.handlers.get('RoomAccessRevoked')!({ roomId: 'b' }); await settle()
  fake.handlers.get('MessageCreated')!({ roomId: 'b' })
  expect(received).toHaveBeenCalledTimes(1)
  expect(revoked).toHaveBeenCalledWith('b')
})
