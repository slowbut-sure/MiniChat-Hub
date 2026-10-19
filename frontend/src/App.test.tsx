import { act, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { MemoryRouter } from 'react-router'
import App from './App'
import { clearSession, currentSession, startSession } from './lib/session'
import type { Session } from './lib/types'
vi.mock('./pages/NotificationBell', () => ({ default: () => null }))

vi.mock('./lib/realtime', () => ({ ChatConnection: class {
  listen = () => () => {}
  getSnapshot = () => 'Disconnected'
  acquire = () => () => {}
  onRevoked = () => () => {}
  onNotification = () => () => {}
  onNotificationRead = () => () => {}
  start = async () => {}
} }))

const session = (): Session => ({ accessToken: 'test-token-not-real', expiresAtUtc: new Date(Date.now() + 60_000).toISOString(), user: { id: 'user-1', username: 'alice' } })
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const fetchMock = vi.fn<typeof fetch>()
function open(path = '/login') { return render(<MemoryRouter initialEntries={[path]}><App /></MemoryRouter>) }
function login() {
  fireEvent.change(screen.getByLabelText('Tên đăng nhập'), { target: { value: 'alice' } })
  fireEvent.change(screen.getByLabelText('Mật khẩu'), { target: { value: 'ExamplePassword9' } })
  fireEvent.click(screen.getByRole('button', { name: 'Đăng nhập' }))
}
beforeEach(() => {
  clearSession()
  vi.stubGlobal('fetch', fetchMock)
  fetchMock.mockReset()
  fetchMock.mockResolvedValue(json({ items: [], nextCursor: null, hasMore: false }))
})
afterEach(() => { clearSession(); vi.useRealTimers(); vi.unstubAllGlobals(); vi.restoreAllMocks() })

it('blocks repeated create submissions and preserves a server rejection for correction', async () => {
  startSession(session())
  let complete: ((response: Response) => void) | undefined
  fetchMock.mockImplementation(async (input, options) => {
    if (String(input) === '/api/rooms' && options?.method === 'POST') {
      return new Promise<Response>(resolve => { complete = resolve })
    }
    return json({ items: [], nextCursor: null, hasMore: false })
  })
  open('/chat/new')
  const name = screen.getByLabelText('Tên phòng')
  fireEvent.change(name, { target: { value: 'My room' } })
  const form = name.closest('form')!
  fireEvent.submit(form)
  fireEvent.submit(form)
  expect(fetchMock.mock.calls.filter(([url]) => url === '/api/rooms')).toHaveLength(1)
  expect(name).toBeDisabled()
  expect(screen.getByRole('button', { name: 'Đang tạo…' })).toBeDisabled()
  await act(async () => { complete!(json({ status: 400, errors: { Name: ['invalid'] } }, 400)) })
  expect(await screen.findByRole('alert')).toBeVisible()
  expect(name).toHaveValue('My room')
  expect(screen.getByRole('button', { name: 'Tạo phòng' })).toBeEnabled()
})

describe('Auth and protected workspace', () => {
  it('identifies the app and makes current session limitations clear', () => {
    open()
    expect(screen.getByRole('link', { name: /MiniChat Hub/ })).toBeVisible()
    expect(screen.getByRole('heading', { name: 'Đăng nhập' })).toBeVisible()
    expect(screen.getByText(/Tải lại trang hoặc đóng tab/)).toBeVisible()
  })
  it('logs in through the API, then sends memory token to rooms without storing it', async () => {
    const storage = vi.spyOn(Storage.prototype, 'setItem')
    fetchMock.mockImplementation(async input => String(input).endsWith('/login') ? json(session()) : json({ items: [], nextCursor: null, hasMore: false }))
    open(); login()
    expect(await screen.findByText('alice')).toBeVisible()
    expect(await screen.findByText('Bạn chưa tham gia phòng nào.')).toBeVisible()
    expect(fetchMock).toHaveBeenCalledWith('/api/auth/login', expect.objectContaining({ method: 'POST', body: JSON.stringify({ username: 'alice', password: 'ExamplePassword9' }) }))
    expect(fetchMock).toHaveBeenCalledWith('/api/rooms/mine?limit=20', expect.objectContaining({ headers: expect.objectContaining({ Authorization: 'Bearer test-token-not-real' }) }))
    expect(storage).not.toHaveBeenCalled()
  })
  it('shows a safe error for failed login without entering the workspace', async () => {
    fetchMock.mockResolvedValue(json({ code: 'invalid_credentials', detail: 'internal details must not render' }, 401))
    open(); login()
    expect(await screen.findByRole('alert')).toHaveTextContent('Tên đăng nhập hoặc mật khẩu không đúng.')
    expect(screen.queryByText('internal details must not render')).not.toBeInTheDocument()
    expect(currentSession()).toBeNull()
    expect(screen.getByRole('button', { name: 'Đăng nhập' })).toBeEnabled()
  })
  it('redirects a protected deep link to login without calling room APIs', () => {
    open('/chat/rooms/private-room')
    expect(screen.getByRole('heading', { name: 'Đăng nhập' })).toBeVisible()
    expect(fetchMock).not.toHaveBeenCalled()
  })
  it('clears session and protected content when expiresAtUtc is reached', async () => {
    vi.useFakeTimers()
    startSession({ ...session(), expiresAtUtc: new Date(Date.now() + 1000).toISOString() })
    open('/chat')
    await act(async () => { await Promise.resolve() })
    expect(screen.getByText('alice')).toBeVisible()
    await act(async () => { await vi.advanceTimersByTimeAsync(1001) })
    expect(screen.getByRole('heading', { name: 'Đăng nhập' })).toBeVisible()
    expect(screen.getByText('Phiên đăng nhập đã hết hạn. Vui lòng đăng nhập lại.')).toBeVisible()
    expect(currentSession()).toBeNull()
    expect(screen.queryByText('alice')).not.toBeInTheDocument()
  })
  it('clears session on authenticated API 401', async () => {
    startSession(session()); fetchMock.mockResolvedValue(json({ code: 'unauthorized' }, 401))
    open('/chat')
    expect(await screen.findByRole('heading', { name: 'Đăng nhập' })).toBeVisible()
    expect(currentSession()).toBeNull()
  })
  it('keeps session on network failure and lets the user retry', async () => {
    startSession(session()); fetchMock.mockRejectedValueOnce(new TypeError('Failed to fetch'))
    open('/chat')
    expect(await screen.findByRole('alert')).toHaveTextContent('Kiểm tra mạng và thử lại')
    expect(currentSession()?.user.username).toBe('alice')
    fireEvent.click(screen.getByRole('button', { name: 'Thử lại danh sách' }))
    expect(await screen.findByText('Bạn chưa tham gia phòng nào.')).toBeVisible()
  })
  it('validates registration before sending and explains duplicate username errors', async () => {
    open('/register')
    fireEvent.change(screen.getByLabelText('Tên đăng nhập'), { target: { value: 'alice' } })
    fireEvent.change(screen.getByLabelText('Mật khẩu'), { target: { value: 'short' } })
    fireEvent.click(screen.getByRole('button', { name: 'Tạo tài khoản' }))
    expect(screen.getByRole('alert')).toHaveTextContent('Mật khẩu cần 12–128 ký tự')
    expect(fetchMock).not.toHaveBeenCalled()
    fetchMock.mockResolvedValue(json({ code: 'username_taken' }, 409))
    fireEvent.change(screen.getByLabelText('Mật khẩu'), { target: { value: 'ExamplePassword9' } })
    fireEvent.click(screen.getByRole('button', { name: 'Tạo tài khoản' }))
    expect(await screen.findByText('Tên đăng nhập này đã được sử dụng.')).toBeVisible()
  })
  it('returns to login with confirmation after successful registration', async () => {
    fetchMock.mockResolvedValue(json({ id: 'new-user', username: 'alice' }, 201))
    open('/register')
    fireEvent.change(screen.getByLabelText('Tên đăng nhập'), { target: { value: 'alice' } })
    fireEvent.change(screen.getByLabelText('Mật khẩu'), { target: { value: 'ExamplePassword9' } })
    fireEvent.click(screen.getByRole('button', { name: 'Tạo tài khoản' }))
    expect(await screen.findByText('Tạo tài khoản thành công. Hãy đăng nhập.')).toBeVisible()
    expect(currentSession()).toBeNull()
  })
  it('loads additional joined rooms using the backend cursor', async () => {
    startSession(session())
    const room = { id: 'room-1', name: 'Room one', description: null, visibility: 'public', ownerId: 'user-1', isMember: true, createdAtUtc: new Date().toISOString() }
    fetchMock.mockResolvedValueOnce(json({ items: [room], nextCursor: 'next-page', hasMore: true }))
      .mockResolvedValueOnce(json({ items: [{ ...room, id: 'room-2', name: 'Room two' }], nextCursor: null, hasMore: false }))
    open('/chat')
    expect(await screen.findByRole('link', { name: /Room one/ })).toBeVisible()
    fireEvent.click(screen.getByRole('button', { name: 'Tải thêm phòng' }))
    expect(await screen.findByRole('link', { name: /Room two/ })).toBeVisible()
    await waitFor(() => expect(fetchMock).toHaveBeenCalledWith('/api/rooms/mine?limit=20&cursor=next-page', expect.objectContaining({ credentials: 'omit' })))
  })
})
