import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, expect, it } from 'vitest'
import { MemoryRouter } from 'react-router'
import App from '../src/App'
import { clearSession, startSession } from '../src/lib/session'
import type { Room, Session } from '../src/lib/types'

// Opt-in integration suite: fetch is never stubbed. Use an isolated migrated database.
const base = import.meta.env.VITE_API_BASE_URL
async function request(path: string, method = 'GET', body?: unknown, session?: Session) {
  if (!base) throw new Error('VITE_API_BASE_URL must point to a real test backend')
  return fetch(base + path, { method, headers: { 'Content-Type': 'application/json', ...(session ? { Authorization: `Bearer ${session.accessToken}` } : {}) }, body: body === undefined ? undefined : JSON.stringify(body) })
}
function open(session: Session, path: string) {
  cleanup()
  act(() => startSession(session))
  render(<MemoryRouter initialEntries={[path]}><App /></MemoryRouter>)
}
afterEach(() => { cleanup(); clearSession() })

it('uses real rooms with an owner and a regular member, including private access and leaving', async () => {
  const suffix = crypto.randomUUID().replaceAll('-', '').slice(0, 12)
  const password = `A9${crypto.randomUUID()}`
  async function account(username: string): Promise<Session> {
    expect((await request('/api/auth/register', 'POST', { username, password })).status).toBe(201)
    const response = await request('/api/auth/login', 'POST', { username, password })
    expect(response.status).toBe(200)
    return response.json() as Promise<Session>
  }
  const owner = await account(`owner_${suffix}`)
  const member = await account(`member_${suffix}`)
  async function create(visibility: 'public' | 'private'): Promise<Room> {
    open(owner, '/chat/new')
    fireEvent.change(screen.getByLabelText('Tên phòng'), { target: { value: `${visibility}_${suffix}` } })
    fireEvent.change(screen.getByLabelText('Quyền truy cập'), { target: { value: visibility } })
    fireEvent.click(screen.getByRole('button', { name: 'Tạo phòng' }))
    await screen.findByRole('heading', { name: `${visibility}_${suffix}` })
    const mine = await request('/api/rooms/mine', 'GET', undefined, owner)
    const page = await mine.json() as { items: Room[] }
    const room = page.items.find(item => item.name === `${visibility}_${suffix}`)
    expect(room).toBeDefined()
    await waitFor(() => expect(within(screen.getByRole('navigation', { name: 'Phòng đã tham gia' })).getByText(`${visibility}_${suffix}`)).toBeVisible())
    return room!
  }
  const publicRoom = await create('public')
  const privateRoom = await create('private')
  expect(screen.queryByRole('button', { name: 'Rời phòng' })).not.toBeInTheDocument()
  expect((await request(`/api/rooms/${privateRoom.id}`, 'GET', undefined, member)).status).toBe(404)
  fireEvent.change(screen.getByLabelText('Thêm bằng tên đăng nhập'), { target: { value: member.user.username } })
  fireEvent.click(screen.getByRole('button', { name: 'Thêm thành viên' }))
  await screen.findByText('Đã thêm thành viên.')
  await screen.findByText(member.user.username)
  const greeting = `Hello from owner ${suffix}`
  await waitFor(() => expect(screen.getByLabelText('Tin nhắn')).toBeEnabled())
  fireEvent.change(screen.getByLabelText('Tin nhắn'), { target: { value: greeting } })
  fireEvent.keyDown(screen.getByLabelText('Tin nhắn'), { key: 'Enter' })
  await screen.findByText('Đã lưu')

  open(member, '/chat/explore')
  await screen.findByRole('heading', { name: publicRoom.name })
  expect(screen.queryByRole('heading', { name: privateRoom.name })).not.toBeInTheDocument()
  fireEvent.change(screen.getByLabelText('Lọc phòng công khai đã tải'), { target: { value: suffix } })
  const card = screen.getByRole('heading', { name: publicRoom.name }).closest('article')!
  fireEvent.click(within(card).getByRole('button', { name: 'Tham gia phòng' }))
  await screen.findByRole('heading', { name: 'Thành viên' })
  await waitFor(() => expect(within(screen.getByRole('navigation', { name: 'Phòng đã tham gia' })).getByText(publicRoom.name)).toBeVisible())

  // Reopen the URL while retaining the in-memory authenticated session.
  open(member, `/chat/rooms/${privateRoom.id}`)
  await screen.findByRole('heading', { name: privateRoom.name })
  await screen.findByText(greeting)
  fireEvent.change(screen.getByLabelText('Tin nhắn'), { target: { value: `Reply ${suffix}` } })
  fireEvent.click(screen.getByRole('button', { name: 'Gửi tin' }))
  await waitFor(() => expect(screen.getAllByText('Đã lưu')).toHaveLength(2))
  expect(screen.queryByLabelText('Thêm bằng tên đăng nhập')).not.toBeInTheDocument()
  expect((await request(`/api/rooms/${privateRoom.id}/members`, 'POST', { username: owner.user.username }, member)).status).toBe(403)
  fireEvent.click(screen.getByRole('button', { name: 'Rời phòng' }))
  fireEvent.click(screen.getByRole('button', { name: 'Xác nhận rời phòng' }))
  await screen.findByRole('heading', { name: 'Một chỗ cho những cuộc trò chuyện.' })
  await waitFor(() => expect(within(screen.getByRole('navigation', { name: 'Phòng đã tham gia' })).queryByText(privateRoom.name)).not.toBeInTheDocument())
  expect((await request(`/api/rooms/${privateRoom.id}/members`, 'GET', undefined, member)).status).toBe(404)
  expect((await request(`/api/rooms/${privateRoom.id}/messages`, 'POST', { content: 'Access check', clientMessageId: crypto.randomUUID() }, member)).status).toBe(404)
})
