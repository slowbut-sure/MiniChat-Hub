import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import RoomChat from './RoomChat'
import { mergeMessages } from '../lib/messages'
import { clearSession, startSession } from '../lib/session'
import type { Message, MessagePage } from '../lib/types'
import { RealtimeContext } from '../lib/realtimeContext'

const fetchMock = vi.fn<typeof fetch>()
const json = (body: unknown) => new Response(JSON.stringify(body), { headers: { 'Content-Type': 'application/json' } })
const message = (sequence: string, content = `message ${sequence}`): Message => ({ id: `id-${sequence}`, roomId: 'a', sender: { id: 'me', username: 'alice' }, content, createdAtUtc: '2026-10-18T10:00:00Z', clientMessageId: `intent-${sequence}`, sequence })
const page = (items: Message[], cursor: string | null = null): MessagePage => ({ items, hasMore: cursor !== null, nextBeforeSequence: cursor, nextAfterSequence: null, highWatermarkSequence: items.at(-1)?.sequence ?? '0' })
beforeEach(() => {
  startSession({ accessToken: 'unit-test', expiresAtUtc: new Date(Date.now() + 60_000).toISOString(), user: { id: 'me', username: 'alice' } })
  vi.stubGlobal('fetch', fetchMock)
  fetchMock.mockReset().mockResolvedValue(json(page([])))
})
afterEach(() => { clearSession(); vi.unstubAllGlobals(); vi.restoreAllMocks() })
async function open() {
  const view = render(<RoomChat roomId="a" />)
  await waitFor(() => expect(screen.getByLabelText('Tin nhắn')).toBeEnabled())
  return view
}
function compose(content: string) { fireEvent.change(screen.getByLabelText('Tin nhắn'), { target: { value: content } }) }

it('loads older pages to locate a notification target and focuses the matching message', async () => {
  fetchMock.mockResolvedValueOnce(json(page([message('50')], '50')))
    .mockResolvedValueOnce(json(page([message('1'), message('2')])))
  render(<RoomChat roomId="a" targetId="id-1" />)
  await screen.findByText('message 1')
  expect(screen.getByText('message 1').closest('li')).toHaveClass('message-target')
  expect(screen.getByText('message 1').closest('li')).toHaveFocus()
  expect(fetchMock.mock.calls[1][0]).toContain('beforeSequence=50')
})

it('cancels old-message lookup when the notification target is removed', async () => {
  let finish: ((response: Response) => void) | undefined
  fetchMock.mockResolvedValueOnce(json(page([message('50')], '50')))
    .mockImplementationOnce(() => new Promise(resolve => { finish = resolve }))
  const view = render(<RoomChat roomId="a" targetId="id-1" />)
  await screen.findByText('Đang tìm tin nhắn được nhắc…')
  const signal = fetchMock.mock.calls[1][1]?.signal
  view.rerender(<RoomChat roomId="a" />)
  await waitFor(() => expect(screen.queryByText('Đang tìm tin nhắn được nhắc…')).not.toBeInTheDocument())
  expect(signal?.aborted).toBe(true)
  expect(screen.getByRole('button', { name: 'Tải tin cũ hơn' })).toBeEnabled()
  await act(async () => { finish!(json(page([message('1')]))) })
  expect(screen.queryByText('message 1')).not.toBeInTheDocument()
})

it.each(['event-first', 'response-first'])('reconciles pending with %s and sorts out-of-order events without duplicates', async order => {
  let deliver: ((message: Message) => void) | undefined
  const realtime = { onPresenceSnapshot: () => () => {}, onPresenceChanged: () => () => {}, onTyping: () => () => {}, setTyping: async () => {}, onMessage: (callback: (message: Message) => void) => { deliver = callback; return () => { deliver = undefined } }, room: (roomId: string, ready?: (ready: boolean) => void) => { expect(roomId).toBe('a'); ready?.(true); return () => {} } }
  render(<RealtimeContext.Provider value={realtime}><RoomChat roomId="a" /></RealtimeContext.Provider>)
  await waitFor(() => expect(screen.getByLabelText('Tin nhắn')).toBeEnabled())
  let respond: ((response: Response) => void) | undefined
  fetchMock.mockImplementationOnce(() => new Promise(resolve => { respond = resolve }))
  compose('official message'); fireEvent.click(screen.getByRole('button', { name: 'Gửi tin' }))
  const body = JSON.parse(String(fetchMock.mock.calls.at(-1)?.[1]?.body)) as { clientMessageId: string }
  const saved = { ...message('3', 'official message'), clientMessageId: body.clientMessageId }
  fetchMock.mockImplementation(async () => json(page([message('2'), saved])))
  if (order === 'event-first') {
    act(() => deliver!(saved))
    expect(screen.queryByText('Đang gửi…')).not.toBeInTheDocument()
    await act(async () => { respond!(json(saved)) })
  } else {
    await act(async () => { respond!(json(saved)) })
    act(() => deliver!(saved))
  }
  await act(async () => { deliver!(message('2')); deliver!(saved); deliver!({ ...message('1', 'wrong room'), roomId: 'b' }) })
  expect(screen.getAllByText('official message')).toHaveLength(1)
  expect(screen.queryByText('wrong room')).not.toBeInTheDocument()
  expect([...screen.getByRole('region', { name: 'Lịch sử tin nhắn' }).querySelectorAll('.message-content')].map(element => element.textContent)).toEqual(['message 2', 'official message'])
})

it('retries an uncertain send with the exact same payload/key and renders only the official server message', async () => {
  await open()
  fetchMock.mockRejectedValueOnce(new TypeError('Network unavailable'))
  compose('  hello\nworld  ')
  fireEvent.click(screen.getByRole('button', { name: 'Gửi tin' }))
  await screen.findByRole('button', { name: 'Thử gửi lại' })
  const firstBody = fetchMock.mock.calls.at(-1)?.[1]?.body
  expect(typeof firstBody).toBe('string')
  const intent = JSON.parse(String(firstBody)) as { content: string; clientMessageId: string }
  expect(intent.content).toBe('  hello\nworld  ')
  expect(intent.clientMessageId).toMatch(/^[0-9a-f-]{36}$/)
  fetchMock.mockResolvedValueOnce(json({ ...message('1', intent.content), clientMessageId: intent.clientMessageId }))
  fireEvent.click(screen.getByRole('button', { name: 'Thử gửi lại' }))
  await screen.findByText('Đã lưu')
  expect(fetchMock.mock.calls.at(-1)?.[1]?.body).toBe(firstBody)
  expect(screen.queryByRole('button', { name: 'Thử gửi lại' })).not.toBeInTheDocument()
  expect(screen.getAllByText('hello world')).toHaveLength(1)
  expect(screen.getByText('alice')).toBeVisible()
})

it('ignores late history and send responses from a room after switching', async () => {
  let finishHistory: ((response: Response) => void) | undefined
  fetchMock.mockImplementationOnce(() => new Promise(resolve => { finishHistory = resolve }))
  const view = render(<RoomChat roomId="a" />)
  fetchMock.mockResolvedValueOnce(json(page([message('2', 'Room B')])) )
  view.rerender(<RoomChat roomId="b" />)
  await screen.findByText('Room B')
  await act(async () => { finishHistory!(json(page([message('1', 'Old history')])) ) })
  expect(screen.queryByText('Old history')).not.toBeInTheDocument()
  let finishSend: ((response: Response) => void) | undefined
  fetchMock.mockImplementationOnce(() => new Promise(resolve => { finishSend = resolve }))
  compose('Old send'); fireEvent.click(screen.getByRole('button', { name: 'Gửi tin' }))
  fetchMock.mockResolvedValueOnce(json(page([message('3', 'Room C')])))
  view.rerender(<RoomChat roomId="c" />)
  await screen.findByText('Room C')
  await act(async () => { finishSend!(json(message('4', 'Old send'))) })
  expect(screen.queryByText('Old send')).not.toBeInTheDocument()
})

it('merges overlapping history without duplicates and sorts Int64 sequences without losing precision', async () => {
  const high = message('9007199254740993')
  const low = message('9007199254740992')
  expect(mergeMessages([high], [low, { ...high, content: 'official' }])).toEqual([low, { ...high, content: 'official' }])
  fetchMock.mockResolvedValueOnce(json(page([message('2')], '2')))
  await open()
  fetchMock.mockResolvedValueOnce(json(page([message('1'), message('2')])))
  fireEvent.click(screen.getByRole('button', { name: 'Tải tin cũ hơn' }))
  await screen.findByText('message 1')
  expect(screen.getAllByText('message 2')).toHaveLength(1)
  expect(fetchMock).toHaveBeenLastCalledWith('/api/rooms/a/messages?limit=50&beforeSequence=2', expect.anything())
  expect(within(screen.getByRole('region', { name: 'Lịch sử tin nhắn' })).getAllByText(/message [12]/).map(item => item.textContent)).toEqual(['message 1', 'message 2'])
})

it('handles Enter, Shift+Enter, composition and empty drafts without accidental sends', async () => {
  await open()
  const input = screen.getByLabelText('Tin nhắn')
  compose('   '); fireEvent.keyDown(input, { key: 'Enter' })
  compose('xin chào')
  fireEvent.compositionStart(input)
  fireEvent.keyDown(input, { key: 'Enter' })
  fireEvent.click(screen.getByRole('button', { name: 'Gửi tin' }))
  fireEvent.compositionEnd(input)
  fireEvent.keyDown(input, { key: 'Enter', shiftKey: true })
  fireEvent.keyDown(input, { key: 'Enter', isComposing: true })
  expect(fetchMock).toHaveBeenCalledTimes(1)
  fetchMock.mockResolvedValueOnce(json(message('1', 'xin chào')))
  fireEvent.keyDown(input, { key: 'Enter' })
  fireEvent.keyDown(input, { key: 'Enter' })
  await screen.findByText('Đã lưu')
  expect(fetchMock).toHaveBeenCalledTimes(2)
})

it('renders HTML-looking content as literal text', async () => {
  fetchMock.mockResolvedValueOnce(json(page([message('1', '<img src=x onerror=alert(1)>')])) )
  await open()
  expect(screen.getByText('<img src=x onerror=alert(1)>')).toBeVisible()
  expect(screen.queryByRole('img')).not.toBeInTheDocument()
})

it('shows a new-message cue instead of scrolling a reader away from older messages', async () => {
  fetchMock.mockResolvedValueOnce(json(page([message('1')])) )
  await open()
  const list = screen.getByRole('region', { name: 'Lịch sử tin nhắn' })
  Object.defineProperties(list, { scrollHeight: { configurable: true, value: 1000 }, clientHeight: { configurable: true, value: 300 } })
  list.scrollTop = 100
  fetchMock.mockResolvedValueOnce(json(message('2', 'new message')))
  compose('new message'); fireEvent.click(screen.getByRole('button', { name: 'Gửi tin' }))
  await screen.findByText('new message')
  const cue = await screen.findByRole('button', { name: 'Có tin mới · Xuống cuối' })
  expect(list.scrollTop).toBe(100)
  fireEvent.click(cue)
  expect(list.scrollTop).toBe(1000)
})

it('preserves the visible message offset when an older page is prepended', async () => {
  fetchMock.mockResolvedValueOnce(json(page([message('2')], '2')))
  await open()
  const list = screen.getByRole('region', { name: 'Lịch sử tin nhắn' })
  list.scrollTop = 100
  const rect = (top: number) => ({ top, bottom: top + 40, left: 0, right: 100, width: 100, height: 40, x: 0, y: top, toJSON: () => ({}) })
  vi.spyOn(list, 'getBoundingClientRect').mockReturnValue(rect(0))
  const anchor = screen.getByText('message 2').closest('li')!
  vi.spyOn(anchor, 'getBoundingClientRect').mockImplementation(() => rect(screen.queryByText('message 1') ? 120 : 20))
  fetchMock.mockResolvedValueOnce(json(page([message('1')])))
  fireEvent.click(screen.getByRole('button', { name: 'Tải tin cũ hơn' }))
  await screen.findByText('message 1')
  expect(list.scrollTop).toBe(200)
})
