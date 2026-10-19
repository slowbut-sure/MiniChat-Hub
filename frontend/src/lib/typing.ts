export interface TypingEvent { roomId: string; userId: string; username: string; isTyping: boolean; expiresInMilliseconds: number; revision: string }

// Ephemeral room lifetime; timers never fetch data or poll the server.
export class RoomTyping {
  private active = false
  private ready = false
  private disposed = false
  private generation = 0
  private last = -Infinity
  private idle?: ReturnType<typeof setTimeout>
  private expiry?: ReturnType<typeof setTimeout>
  private users = new Map<string, { name: string; until: number; revision: bigint }>()
  private queue = Promise.resolve()
  constructor(private room: string, private self: string, private send: (value: boolean) => Promise<void>, private changed: (names: string[]) => void) {}
  setReady = (ready: boolean) => {
    this.ready = ready
    if (!ready) { this.generation++; this.active = false; clearTimeout(this.idle); clearTimeout(this.expiry); this.users.clear(); this.changed([]) }
  }
  edit(content: string) {
    if (!content.trim()) { this.stop(); return }
    if (!this.ready || this.disposed) return
    clearTimeout(this.idle)
    this.idle = setTimeout(() => this.stop(), 1500)
    if (!this.active || Date.now() - this.last >= 1000) {
      this.active = true; this.last = Date.now(); this.emit(true)
    }
  }
  stop() {
    clearTimeout(this.idle)
    if (this.active) { this.active = false; this.emit(false) }
  }
  private emit(value: boolean) {
    // Serialize true/false and isolate all failures from the message send path.
    const generation = this.generation
    this.queue = this.queue.then(async () => { if (generation === this.generation && this.ready && !this.disposed) await this.send(value) }).catch(() => undefined)
  }
  event = (value: TypingEvent) => {
    if (!this.ready || this.disposed || value.roomId !== this.room || value.userId === this.self) return
    const revision = BigInt(value.revision)
    if ((this.users.get(value.userId)?.revision ?? -1n) >= revision) return
    this.users.set(value.userId, { name: value.username, until: value.isTyping ? Date.now() + Math.min(5000, Math.max(0, value.expiresInMilliseconds)) : 0, revision })
    this.render()
  }
  private render = () => {
    clearTimeout(this.expiry)
    const active = [...this.users.values()].filter(user => user.until > Date.now())
    this.changed(active.map(user => user.name))
    if (active.length) this.expiry = setTimeout(this.render, Math.min(...active.map(user => user.until)) - Date.now())
  }
  dispose() {
    this.stop()
    // Subscription cleanup is authoritative on unmount; queued updates must not leak into another room.
    this.disposed = true; clearTimeout(this.idle); clearTimeout(this.expiry); this.users.clear()
  }
}
