import { expect, it, vi } from 'vitest'
import { RoomPresence } from './presence'

it('uses snapshot as baseline, deduplicates users and applies ordered transitions only', () => {
  const changed = vi.fn()
  const presence = new RoomPresence('room', changed)
  const user = { userId: 'a', username: 'Alice' }
  presence.event({ roomId: 'room', user, isOnline: true, revision: '1' })
  expect(changed).not.toHaveBeenCalled()
  presence.snapshot({ roomId: 'room', users: [user, user], revision: '1' })
  expect(changed).toHaveBeenLastCalledWith([user])
  presence.event({ roomId: 'elsewhere', user, isOnline: false, revision: '3' })
  presence.event({ roomId: 'room', user, isOnline: false, revision: '2' })
  expect(changed).toHaveBeenLastCalledWith([])
  presence.event({ roomId: 'room', user, isOnline: true, revision: '1' })
  presence.snapshot({ roomId: 'room', users: [user], revision: '1' })
  expect(changed).toHaveBeenLastCalledWith([])
})

it('clears stale presence on disconnect and accepts a fresh server snapshot after restart', () => {
  const changed = vi.fn()
  const presence = new RoomPresence('room', changed)
  presence.snapshot({ roomId: 'room', users: [{ userId: 'a', username: 'Alice' }], revision: '100' })
  presence.clear()
  expect(changed).toHaveBeenLastCalledWith(null)
  presence.snapshot({ roomId: 'room', users: [], revision: '1' })
  expect(changed).toHaveBeenLastCalledWith([])
})
