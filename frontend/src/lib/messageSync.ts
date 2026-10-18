import { api, errorText, isAborted } from './api'
import type { Message, MessagePage } from './types'

/** Per mounted room: only completed REST snapshots advance the verified watermark. */
export class MessageSync {
  private verified: string | null = null
  private observed = 0n
  private ready = false
  private disposed = false
  private active: AbortController | null = null
  constructor(private roomId: string, private callbacks: {
    page: (page: MessagePage, initial: boolean) => void
    message: (message: Message) => void
    state: (busy: boolean, error: string) => void
  }) {}
  setReady = (ready: boolean) => {
    if (this.disposed) return
    this.ready = ready
    if (!ready) { this.active?.abort(); this.active = null; this.callbacks.state(false, '') }
    else void this.run()
  }
  event = (message: Message) => {
    if (this.disposed || message.roomId !== this.roomId) return
    this.observed = this.observed > BigInt(message.sequence) ? this.observed : BigInt(message.sequence)
    this.callbacks.message(message)
    if (this.ready && this.verified !== null && this.observed > BigInt(this.verified)) void this.run()
  }
  retry = () => { if (this.ready) void this.run() }
  dispose() { this.disposed = true; this.ready = false; this.active?.abort(); this.active = null }
  private async run() {
    if (!this.ready || this.disposed || this.active) return
    const controller = new AbortController()
    this.active = controller
    const valid = () => !controller.signal.aborted && !this.disposed
    const get = (query: string) => api<MessagePage>(`/api/rooms/${this.roomId}/messages?limit=50${query}`, { signal: controller.signal })
    this.callbacks.state(true, '')
    try {
      if (this.verified === null) {
        const page = await get('')
        if (!valid()) return
        this.callbacks.page(page, true)
        this.verified = page.highWatermarkSequence
      } else {
        // Always query after reconnect, even if no newer event was observed.
        await this.catchUp(get, valid)
      }
      // Events merged during HTTP can exceed its fixed snapshot; verify that tail too.
      while (valid() && this.observed > BigInt(this.verified!)) {
        const before: string | null = this.verified
        await this.catchUp(get, valid)
        if (valid() && before === this.verified) throw new Error('Snapshot did not reach observed event')
      }
      if (valid()) this.callbacks.state(false, '')
    } catch (failure) {
      if (valid() && !isAborted(failure)) this.callbacks.state(false, errorText(failure))
    } finally { if (this.active === controller) this.active = null }
  }
  private async catchUp(get: (query: string) => Promise<MessagePage>, valid: () => boolean) {
    let cursor = this.verified!
    let high: string | null = null
    do {
      const page = await get(`&afterSequence=${cursor}${high === null ? '' : `&throughSequence=${high}`}`)
      if (!valid()) return
      high ??= page.highWatermarkSequence
      if (page.highWatermarkSequence !== high || BigInt(high) < BigInt(cursor)) throw new Error('Invalid synchronization snapshot')
      this.callbacks.page(page, false)
      if (!page.hasMore) { this.verified = high; return }
      if (!page.nextAfterSequence || BigInt(page.nextAfterSequence) <= BigInt(cursor)) throw new Error('Non-advancing cursor')
      cursor = page.nextAfterSequence
    } while (valid())
  }
}
