import type { PresenceSnapshot, PresenceChanged } from './presence'
import type { TypingEvent } from './typing'
import { HubConnectionBuilder, HubConnectionState, LogLevel } from '@microsoft/signalr'
import { currentSession, subscribeSession } from './session'
import type { Message, Session, Notification, NotificationRead } from './types'

export type ConnectionStatus = 'Connecting' | 'Connected' | 'Reconnecting' | 'Disconnected'
interface HubResult { success: boolean; error: { code: string } | null }
type DurableEvent<T> = T & { eventId?: string; version?: number }
// A replacement session must wait until the previous transport has stopped.
let stopped: Promise<void> = Promise.resolve()

export class ChatConnection {
  private connection
  private owner: Session
  private refs = 0
  private disposed = false
  private starting = false
  private cancelDelay?: () => void
  private epoch = 0
  private roomReady?: (ready: boolean) => void
  private status: ConnectionStatus = 'Disconnected'
  private listeners = new Set<() => void>()
  private messages = new Set<(message: Message) => void>()
  private revocations = new Set<(roomId: string) => void>()
  private notifications = new Set<(value: Notification) => void>()
  private presenceSnapshots = new Set<(value: PresenceSnapshot) => void>()
  private presenceChanges = new Set<(value: PresenceChanged) => void>()
  private typing = new Set<(value: TypingEvent) => void>()
  private reads = new Set<(value: NotificationRead) => void>()
  private desired: string | null = null
  private subscribed: string | null = null
  private blocked = new Set<string>()
  private seenEvents = new Set<string>()
  private queue: Promise<void> = Promise.resolve()
  private unsubscribeSession?: () => void

  constructor(session: Session) {
    this.owner = session
    this.connection = new HubConnectionBuilder()
      .withUrl(`${(import.meta.env.VITE_API_BASE_URL ?? '').replace(/\/$/, '')}/hubs/chat`, {
        accessTokenFactory: () => currentSession() === this.owner ? currentSession()?.accessToken ?? '' : '',
        withCredentials: false,
        logMessageContent: false,
      })
      .configureLogging(LogLevel.None)
      .withAutomaticReconnect([0, 2000, 10000, 30000])
      .build()
    // Register exactly once, before any start; callbacks never log payloads or URLs.
    this.connection.on('MessageCreated', (message: DurableEvent<Message>) => {
      if (this.valid() && message.roomId === this.desired && !this.blocked.has(message.roomId) && this.acceptEvent(message)) this.messages.forEach(listener => listener(message))
    })
    this.connection.on('RoomAccessRevoked', ({ roomId }: { roomId: string }) => this.revoke(roomId))
    this.connection.on('NotificationCreated', (value: DurableEvent<Notification>) => { if (this.valid() && this.acceptEvent(value)) this.notifications.forEach(listener => listener(value)) })
    this.connection.on('RoomPresenceSnapshot', (value: PresenceSnapshot) => { if (this.valid() && value.roomId === this.desired && !this.blocked.has(value.roomId)) this.presenceSnapshots.forEach(listener => listener(value)) })
    this.connection.on('RoomPresenceChanged', (value: PresenceChanged) => { if (this.valid() && value.roomId === this.desired && !this.blocked.has(value.roomId)) this.presenceChanges.forEach(listener => listener(value)) })
    this.connection.on('UserTypingChanged', (value: TypingEvent) => { if (this.valid() && value.roomId === this.desired && !this.blocked.has(value.roomId)) this.typing.forEach(listener => listener(value)) })
    this.connection.on('NotificationRead', (value: DurableEvent<NotificationRead>) => { if (this.valid() && this.acceptEvent(value)) this.reads.forEach(listener => listener(value)) })
    this.connection.onreconnecting(() => { if (this.valid()) { this.epoch++; this.roomReady?.(false); this.subscribed = null; this.setStatus('Reconnecting') } })
    this.connection.onreconnected(() => { if (this.valid()) { this.subscribed = null; this.setStatus('Connected'); this.sync() } })
    this.connection.onclose(() => { this.epoch++; this.roomReady?.(false); this.subscribed = null; if (!this.disposed && !this.starting) this.setStatus('Disconnected') })
  }
  private valid() { return !this.disposed && currentSession() === this.owner }
  private acceptEvent(value: { eventId?: string; version?: number }) {
    // Legacy DTOs still merge by entity ID during a rolling client upgrade.
    if (value.version === undefined && value.eventId === undefined) return true
    if (value.version !== 1 || !value.eventId || this.seenEvents.has(value.eventId)) return false
    this.seenEvents.add(value.eventId)
    if (this.seenEvents.size > 2048) this.seenEvents.delete(this.seenEvents.values().next().value!)
    return true
  }
  private setStatus(value: ConnectionStatus) { this.status = value; this.listeners.forEach(listener => listener()) }
  getSnapshot = () => this.status
  listen = (listener: () => void) => { this.listeners.add(listener); return () => { this.listeners.delete(listener) } }
  onMessage = (listener: (message: Message) => void) => { this.messages.add(listener); return () => { this.messages.delete(listener) } }
  onRevoked = (listener: (roomId: string) => void) => { this.revocations.add(listener); return () => { this.revocations.delete(listener) } }
  onNotification = (listener: (value: Notification) => void) => { this.notifications.add(listener); return () => { this.notifications.delete(listener) } }
  onNotificationRead = (listener: (value: NotificationRead) => void) => { this.reads.add(listener); return () => { this.reads.delete(listener) } }
  onPresenceSnapshot = (listener: (value: PresenceSnapshot) => void) => { this.presenceSnapshots.add(listener); return () => { this.presenceSnapshots.delete(listener) } }
  onPresenceChanged = (listener: (value: PresenceChanged) => void) => { this.presenceChanges.add(listener); return () => { this.presenceChanges.delete(listener) } }
  onTyping = (listener: (value: TypingEvent) => void) => { this.typing.add(listener); return () => { this.typing.delete(listener) } }
  async setTyping(roomId: string, value: boolean) {
    if (!this.valid() || this.subscribed !== roomId || this.desired !== roomId || this.connection.state !== HubConnectionState.Connected) return
    try { await this.connection.invoke<HubResult>('SetTyping', roomId, value) } catch { /* Ephemeral typing cannot fail message sending. */ }
  }
  acquire() {
    this.refs++
    this.unsubscribeSession ??= subscribeSession(() => { if (!this.valid()) this.dispose() })
    // StrictMode setup/cleanup/setup settles before creating a transport.
    queueMicrotask(() => { if (this.refs && this.valid()) void this.start() })
    return () => {
      this.refs--
      queueMicrotask(() => { if (!this.refs) this.dispose() })
    }
  }
  async start() {
    if (!this.valid() || this.starting || this.connection.state !== HubConnectionState.Disconnected) return
    this.starting = true
    this.setStatus('Connecting')
    try {
      await stopped
      for (const delay of [0, 1000, 2000, 5000, 10000]) {
        if (delay) await new Promise<void>(resolve => {
          const timer = setTimeout(() => { this.cancelDelay = undefined; resolve() }, delay)
          this.cancelDelay = () => { clearTimeout(timer); resolve() }
        })
        if (!this.valid() || !this.refs) return
        try {
          await this.connection.start()
          if (this.valid()) { this.setStatus('Connected'); this.sync() }
          return
        } catch { if (!this.valid()) return }
      }
      if (this.valid()) this.setStatus('Disconnected')
    } catch { if (this.valid()) this.setStatus('Disconnected') }
    finally { this.starting = false }
  }
  room(roomId: string, ready?: (ready: boolean) => void) {
    this.roomReady?.(false)
    this.roomReady = ready
    this.desired = roomId
    this.blocked.delete(roomId) // Explicitly opening again permits a fresh DB permission check.
    this.sync()
    if (this.subscribed === roomId && this.connection.state === HubConnectionState.Connected) ready?.(true)
    return () => { if (this.roomReady === ready && this.desired === roomId) { ready?.(false); this.roomReady = undefined; this.desired = null; this.sync() } }
  }
  private revoke(roomId: string) {
    if (!this.valid()) return
    this.blocked.add(roomId)
    if (this.desired === roomId) { this.roomReady?.(false); this.desired = null }
    this.revocations.forEach(listener => listener(roomId))
    this.sync()
  }
  private sync() {
    const epoch = this.epoch
    this.queue = this.queue.then(async () => {
      if (!this.valid() || epoch !== this.epoch || this.connection.state !== HubConnectionState.Connected) return
      if (this.subscribed && this.subscribed !== this.desired) {
        const result = await this.connection.invoke<HubResult>('UnsubscribeRoom', this.subscribed)
        if (epoch !== this.epoch || !this.valid()) return
        if (!result.success) throw new Error('unsubscribe_failed')
        this.subscribed = null
      }
      const room = this.desired
      if (room && this.subscribed !== room && !this.blocked.has(room)) {
        const result = await this.connection.invoke<HubResult>('SubscribeRoom', room)
        if (epoch !== this.epoch || !this.valid()) return
        if (result.success) { this.subscribed = room; if (this.desired === room) this.roomReady?.(true) }
        else if (['room_not_found', 'membership_required'].includes(result.error?.code ?? '')) this.revoke(room)
        else throw new Error('subscribe_failed')
      }
    }).catch(async () => {
      // If group cleanup is uncertain, discard this transport rather than retain old groups.
      if (this.valid() && epoch === this.epoch && this.connection.state === HubConnectionState.Connected) { this.roomReady?.(false); await this.connection.stop().catch(() => undefined); this.subscribed = null; this.setStatus('Disconnected') }
    })
  }
  private dispose() {
    if (this.disposed) return
    this.disposed = true
    this.cancelDelay?.(); this.cancelDelay = undefined
    this.epoch++; this.roomReady?.(false); this.roomReady = undefined
    this.unsubscribeSession?.()
    this.desired = null; this.subscribed = null
    this.messages.clear(); this.revocations.clear(); this.blocked.clear()
    this.seenEvents.clear()
    this.notifications.clear(); this.reads.clear(); this.typing.clear(); this.presenceSnapshots.clear(); this.presenceChanges.clear()
    this.setStatus('Disconnected')
    this.connection.off('MessageCreated'); this.connection.off('RoomAccessRevoked')
    this.connection.off('RoomPresenceSnapshot'); this.connection.off('RoomPresenceChanged')
    this.connection.off('UserTypingChanged'); this.connection.off('NotificationCreated'); this.connection.off('NotificationRead')
    const transportStop = this.connection.stop().catch(() => undefined)
    stopped = Promise.all([stopped, transportStop]).then(() => undefined)
  }
}
