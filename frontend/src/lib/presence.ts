export interface PresenceUser { userId: string; username: string }
export interface PresenceSnapshot { roomId: string; users: PresenceUser[]; revision: string }
export interface PresenceChanged { roomId: string; user: PresenceUser; isOnline: boolean; revision: string }

// Snapshot is the baseline; deltas preceding it are already represented in that snapshot.
export class RoomPresence {
  private revision = -1n
  private users = new Map<string, PresenceUser>()
  constructor(private roomId: string, private changed: (users: PresenceUser[] | null) => void) {}
  clear = () => { this.revision = -1n; this.users.clear(); this.changed(null) }
  snapshot = (value: PresenceSnapshot) => {
    if (value.roomId !== this.roomId || BigInt(value.revision) < this.revision) return
    this.revision = BigInt(value.revision)
    this.users = new Map(value.users.map(user => [user.userId, user]))
    this.render()
  }
  event = (value: PresenceChanged) => {
    if (value.roomId !== this.roomId || this.revision < 0n || BigInt(value.revision) <= this.revision) return
    this.revision = BigInt(value.revision)
    if (value.isOnline) this.users.set(value.user.userId, value.user)
    else this.users.delete(value.user.userId)
    this.render()
  }
  private render() { this.changed([...this.users.values()].sort((a, b) => a.username.localeCompare(b.username))) }
}
