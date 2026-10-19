import { api, errorText, isAborted } from './api'
import type { Notification, NotificationRead, Page } from './types'

export interface NotificationState { items: Notification[]; count: number | null; cursor: string | null; loading: boolean; busy: boolean; error: string }
export const emptyNotifications: NotificationState = { items: [], count: null, cursor: null, loading: true, busy: false, error: '' }

/** Session-local cache. Events invalidate the server count; never increment/decrement it. */
export class Notifications {
  private state = { ...emptyNotifications }
  private controller = new AbortController()
  private version = 0
  private running = false
  private dirty = false
  private wanted = 20
  private read = new Map<string, string>()
  constructor(private emit: (state: NotificationState) => void) {}
  private update(patch: Partial<NotificationState>) { if (!this.controller.signal.aborted) { this.state = { ...this.state, ...patch }; this.emit(this.state) } }
  created = (value: Notification) => {
    const map = new Map(this.state.items.map(item => [item.id, item]))
    const existing = map.get(value.id)
    map.set(value.id, { ...value, preview: existing?.preview ?? null, readAtUtc: this.read.get(value.id) ?? existing?.readAtUtc ?? value.readAtUtc })
    this.update({ items: [...map.values()].sort((a, b) => b.createdAtUtc.localeCompare(a.createdAtUtc) || b.id.localeCompare(a.id)) })
    this.refresh()
  }
  changed = (value: NotificationRead) => {
    if (value.notificationId) {
      this.read.set(value.notificationId, value.readAtUtc)
      this.update({ items: this.state.items.map(item => item.id === value.notificationId ? { ...item, readAtUtc: value.readAtUtc } : item) })
    }
    // read-all is an invalidation, not permission to mark concurrently-created items read.
    this.refresh()
  }
  revoked = (roomId: string) => {
    this.update({ items: this.state.items.map(item => item.roomId === roomId ? { ...item, preview: null } : item) })
    this.refresh()
  }
  refresh = () => { this.version++; this.dirty = true; void this.run() }
  more = () => { if (!this.state.loading && this.state.cursor) { this.wanted += 20; this.refresh() } }
  async mark(id?: string) {
    if (this.state.busy || this.controller.signal.aborted) return
    this.update({ busy: true, error: '' })
    try {
      await api<void>(id ? `/api/notifications/${id}/read` : '/api/notifications/read-all', { method: 'PUT', signal: this.controller.signal })
      this.refresh()
    } catch (failure) { if (!isAborted(failure)) this.update({ error: errorText(failure) }) }
    finally { this.update({ busy: false }) }
  }
  dispose() { this.controller.abort(); this.read.clear(); this.state = { ...emptyNotifications } }
  private async run() {
    if (this.running || this.controller.signal.aborted) return
    this.running = true
    try {
      while (this.dirty && !this.controller.signal.aborted) {
        this.dirty = false
        const version = this.version
        this.update({ loading: true, error: '' })
        try {
          const items: Notification[] = []
          let cursor: string | null = null
          do {
            const page: Page<Notification> = await api(`/api/notifications?limit=20${cursor ? `&cursor=${encodeURIComponent(cursor)}` : ''}`, { signal: this.controller.signal })
            items.push(...page.items); cursor = page.nextCursor
          } while (cursor && items.length < this.wanted && version === this.version && !this.controller.signal.aborted)
          const count = await api<{ count: number }>('/api/notifications/unread-count', { signal: this.controller.signal })
          if (version !== this.version || this.controller.signal.aborted) continue
          const map = new Map(items.map(item => {
            if (item.readAtUtc) this.read.set(item.id, item.readAtUtc)
            return [item.id, { ...item, readAtUtc: this.read.get(item.id) ?? item.readAtUtc }]
          }))
          this.update({ items: [...map.values()], count: count.count, cursor, loading: false })
        } catch (failure) {
          if (!isAborted(failure)) this.update({ loading: false, error: errorText(failure) })
        }
      }
    } finally { this.running = false }
  }
}
