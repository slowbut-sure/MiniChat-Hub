import { act, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { MemoryRouter, useLocation } from 'react-router'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import NotificationBell from './NotificationBell'
import { clearSession, startSession } from '../lib/session'
import type { Notification, NotificationRead } from '../lib/types'
import type { ConnectionStatus } from '../lib/realtime'

const fetchMock = vi.fn<typeof fetch>()
const item: Notification = { id: 'n1', roomId: 'r1', messageId: 'm1', type: 'mention', createdAtUtc: '2026-10-19T00:00:00Z', readAtUtc: null, preview: 'A mention' }
const json = (value: unknown, status = 200) => new Response(JSON.stringify(value), { status })
beforeEach(() => { startSession({ user: { id: 'me', username: 'me' }, accessToken: 'unit', expiresAtUtc: new Date(Date.now() + 60_000).toISOString() }); vi.stubGlobal('fetch', fetchMock); fetchMock.mockReset() })
afterEach(() => { clearSession(); vi.unstubAllGlobals() })
function Location() { const location = useLocation(); return <p data-testid="location">{location.pathname}{location.search}</p> }
function open() {
  let created: ((value: Notification) => void) | undefined
  let read: ((value: NotificationRead) => void) | undefined
  let status: (() => void) | undefined
  const connection = {
    onNotification: (listener: (value: Notification) => void) => { created = listener; return () => { created = undefined } },
    onNotificationRead: (listener: (value: NotificationRead) => void) => { read = listener; return () => { read = undefined } },
    onRevoked: () => () => {},
    listen: (listener: () => void) => { status = listener; return () => { status = undefined } },
    getSnapshot: (): ConnectionStatus => 'Connected',
  }
  render(<MemoryRouter><NotificationBell connection={connection} /><Location /></MemoryRouter>)
  fireEvent.click(screen.getByRole('button', { name: 'Thông báo' }))
  return { created: (value: Notification) => created!(value), read: (value: NotificationRead) => read!(value), reconnect: () => status!() }
}
it('displays new notifications once and reconciles another-tab read and reconnect count', async () => {
  let rows: Notification[] = []; let count = 0
  fetchMock.mockImplementation(async input => json(String(input).endsWith('unread-count') ? { count } : { items: rows, nextCursor: null, hasMore: false }))
  const events = open()
  await screen.findByText('Chưa có thông báo.')
  rows = [item]; count = 1
  await act(async () => { events.created(item); events.created(item) })
  await waitFor(() => expect(screen.getByLabelText('Số thông báo chưa đọc')).toHaveTextContent('1'))
  expect(screen.getAllByText('A mention')).toHaveLength(1)
  rows = [{ ...item, readAtUtc: '2026-10-19T01:00:00Z' }]; count = 0
  await act(async () => events.read({ notificationId: 'n1', readAtUtc: rows[0].readAtUtc! }))
  await screen.findByText('Đã đọc')
  count = 3
  await act(async () => events.reconnect())
  await waitFor(() => expect(screen.getByLabelText('Số thông báo chưa đọc')).toHaveTextContent('3'))
})
it('checks current room access before navigating and explains denied access', async () => {
  fetchMock.mockImplementation(async input => json(String(input).startsWith('/api/rooms/') ? { code: 'room_not_found' } : String(input).endsWith('unread-count') ? { count: 1 } : { items: [item], nextCursor: null, hasMore: false }, String(input).startsWith('/api/rooms/') ? 404 : 200))
  open(); await screen.findByText('A mention')
  fireEvent.click(screen.getByRole('button', { name: /Bạn được nhắc/ }))
  expect(await screen.findByRole('alert')).toHaveTextContent('không còn quyền')
  expect(screen.getByTestId('location')).toHaveTextContent(/^\/$/)
})
