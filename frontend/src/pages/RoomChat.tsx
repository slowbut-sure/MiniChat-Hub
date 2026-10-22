import { RoomPresence, type PresenceUser } from '../lib/presence'
import { RoomTyping } from '../lib/typing'
import { Fragment, useEffect, useEffectEvent, useLayoutEffect, useRef, useState } from 'react'
import type { FormEvent, KeyboardEvent } from 'react'
import { api, errorText, isAborted } from '../lib/api'
import { mergeMessages } from '../lib/messages'
import { useSession } from '../lib/session'
import type { Message, MessagePage } from '../lib/types'
import { useRealtime } from '../lib/realtimeContext'
import { MessageSync } from '../lib/messageSync'
import { Avatar, Button, Skeleton } from '../components/ui'
import { Icon } from '../components/Icon'
import { MessageText } from '../components/MessageText'

interface PendingMessage { clientMessageId: string; content: string; status: 'sending' | 'failed'; error?: string }
interface ScrollPosition { bottom: boolean; key?: string; offset: number }

// Keying the inner component also protects callers that change roomId without remounting.
export default function RoomChat({ roomId, targetId = null, targetVisit = '', onPresence }: { roomId: string; targetId?: string | null; targetVisit?: string; onPresence?: (users: PresenceUser[] | null) => void }) {
  return <Conversation key={roomId} roomId={roomId} targetId={targetId} targetVisit={targetVisit} onPresence={onPresence} />
}
function Conversation({ roomId, targetId, targetVisit, onPresence }: { roomId: string; targetId: string | null; targetVisit: string; onPresence?: (users: PresenceUser[] | null) => void }) {
  const { session } = useSession()
  const [messages, setMessages] = useState<Message[]>([])
  const [pending, setPending] = useState<PendingMessage[]>([])
  const [online, setOnline] = useState<PresenceUser[] | null>(null)
  const reportPresence = useEffectEvent((users: PresenceUser[] | null) => { setOnline(users); onPresence?.(users) })
  const [typingNames, setTypingNames] = useState<string[]>([])
  const typing = useRef<RoomTyping | null>(null)
  const [draft, setDraft] = useState('')
  const [error, setError] = useState('')
  const [inputError, setInputError] = useState('')
  const [loading, setLoading] = useState(true)
  const [loaded, setLoaded] = useState(false)
  const [cursor, setCursor] = useState<string | null>(null)
  const [unseen, setUnseen] = useState(false)
  const [syncBusy, setSyncBusy] = useState(false)
  const [syncError, setSyncError] = useState('')
  const [locating, setLocating] = useState(false)
  const [targetError, setTargetError] = useState('')
  const [targetRetry, setTargetRetry] = useState(0)
  const synchronizer = useRef<MessageSync | null>(null)
  const scroll = useRef<HTMLDivElement>(null)
  const position = useRef<ScrollPosition | null>(null)
  const lifetime = useRef<AbortController | null>(null)
  const reading = useRef(false)
  const sending = useRef(new Set<string>())
  const composing = useRef(false)
  const draftValue = useRef('')
  const path = `/api/rooms/${roomId}/messages`
  const realtime = useRealtime()
  const receive = useEffectEvent((message: Message) => {
    if (message.roomId !== roomId || lifetime.current?.signal.aborted) return
    if (!messages.some(item => item.id === message.id)) rememberScroll(true)
    setMessages(old => mergeMessages(old, [message]))
    if (message.sender.id === session?.user.id) setPending(old => old.filter(item => item.clientMessageId !== message.clientMessageId))
  })
  const receivePage = useEffectEvent((page: MessagePage, initial: boolean) => {
    if (initial) { position.current = { bottom: true, offset: 0 }; setCursor(page.nextBeforeSequence); setLoaded(true); setLoading(false) }
    else if (page.items.some(message => !messages.some(old => old.id === message.id))) rememberScroll(true)
    setMessages(old => mergeMessages(old, page.items))
  })
  const locate = useEffectEvent(async (id: string, signal: AbortSignal) => {
    setLocating(true); setTargetError('')
    try {
      let found = messages.some(message => message.id === id)
      let next = cursor
      while (!found && next && !signal.aborted) {
        const page = await api<MessagePage>(`${path}?limit=50&beforeSequence=${encodeURIComponent(next)}`, { signal })
        if (signal.aborted) return
        rememberScroll(false)
        setMessages(old => mergeMessages(old, page.items)); setCursor(page.nextBeforeSequence)
        found = page.items.some(message => message.id === id)
        if (page.nextBeforeSequence === next) throw new Error('Non-advancing history cursor')
        next = page.nextBeforeSequence
      }
      if (!signal.aborted && !found) setTargetError('Không tìm thấy tin nhắn trong lịch sử phòng.')
    } catch (failure) { if (!signal.aborted) setTargetError(errorText(failure)) }
    finally { if (!signal.aborted) setLocating(false) }
  })
  const resetLocation = useEffectEvent(() => { setLocating(false); setTargetError('') })
  useEffect(() => {
    if (!loaded || !targetId) { resetLocation(); return }
    const controller = new AbortController()
    void locate(targetId, controller.signal)
    return () => controller.abort()
  }, [loaded, targetId, targetRetry, targetVisit])
  const focusedTarget = useRef<string | null>(null)
  useLayoutEffect(() => { focusedTarget.current = null }, [targetVisit])
  useLayoutEffect(() => {
    if (!targetId) { focusedTarget.current = null; return }
    if (focusedTarget.current === targetId) return
    const element = [...(scroll.current?.querySelectorAll<HTMLElement>('[data-message-key]') ?? [])].find(item => item.dataset.messageKey === targetId)
    if (element) { position.current = null; element.scrollIntoView?.({ block: 'center' }); element.focus({ preventScroll: true }); focusedTarget.current = targetId }
  }, [messages, targetId, targetVisit])

  function nearBottom() {
    const element = scroll.current
    return !element || element.scrollHeight - element.scrollTop - element.clientHeight <= 80
  }
  function rememberScroll(append: boolean) {
    const element = scroll.current
    if (!element) return
    const bottom = append && nearBottom()
    const top = element.getBoundingClientRect().top
    const anchor = [...element.querySelectorAll<HTMLElement>('[data-message-key]')].find(item => item.getBoundingClientRect().bottom > top)
    position.current = { bottom, key: anchor?.dataset.messageKey, offset: anchor ? anchor.getBoundingClientRect().top - top : 0 }
    if (append && !bottom) setUnseen(true)
  }
  useLayoutEffect(() => {
    const element = scroll.current
    const saved = position.current
    position.current = null
    if (!element || !saved) return
    if (saved.bottom) element.scrollTop = element.scrollHeight
    else if (saved.key) {
      const anchor = [...element.querySelectorAll<HTMLElement>('[data-message-key]')].find(item => item.dataset.messageKey === saved.key)
      if (anchor) element.scrollTop += anchor.getBoundingClientRect().top - element.getBoundingClientRect().top - saved.offset
    }
  }, [messages, pending])

  useEffect(() => {
    const controller = new AbortController()
    lifetime.current = controller
    const sync = new MessageSync(roomId, {
      page: (page, initial) => receivePage(page, initial),
      message: message => receive(message),
      state: (busy, failure) => { setSyncBusy(busy); setSyncError(failure); if (failure) setLoading(false) },
    })
    synchronizer.current = sync
    const presence = new RoomPresence(roomId, users => reportPresence(users))
    const offSnapshot = realtime?.onPresenceSnapshot(presence.snapshot)
    const offPresence = realtime?.onPresenceChanged(presence.event)
    const indicator = new RoomTyping(roomId, session?.user.id ?? '', value => realtime?.setTyping(roomId, value) ?? Promise.resolve(), setTypingNames)
    typing.current = indicator
    const offTyping = realtime?.onTyping(indicator.event)
    const off = realtime?.onMessage(sync.event)
    // Handler first, permission-checked subscription ack second, HTTP snapshot last.
    const release = realtime?.room(roomId, ready => { if (!ready) presence.clear(); indicator.setReady(ready); sync.setReady(ready) })
    if (!realtime) sync.setReady(true)
    return () => { controller.abort(); offSnapshot?.(); offPresence?.(); indicator.dispose(); offTyping?.(); sync.dispose(); off?.(); release?.() }
  }, [realtime, roomId, session?.user.id])

  async function loadHistory() {
    if (!loaded) { synchronizer.current?.retry(); return }
    const controller = lifetime.current
    if (reading.current || loading || !controller || controller.signal.aborted) return
    reading.current = true
    setLoading(true); setError('')
    try {
      const page = await api<MessagePage>(`${path}?limit=50${loaded && cursor ? `&beforeSequence=${encodeURIComponent(cursor)}` : ''}`, { signal: controller.signal })
      if (controller.signal.aborted) return
      if (loaded) rememberScroll(false)
      else position.current = { bottom: true, offset: 0 }
      setMessages(old => mergeMessages(old, page.items))
      setCursor(page.nextBeforeSequence); setLoaded(true)
    } catch (failure) { if (!controller.signal.aborted && !isAborted(failure)) setError(errorText(failure)) }
    finally { reading.current = false; if (!controller.signal.aborted) setLoading(false) }
  }
  async function send(intent: PendingMessage) {
    const controller = lifetime.current
    if (sending.current.has(intent.clientMessageId) || !controller || controller.signal.aborted) return
    typing.current?.stop()
    sending.current.add(intent.clientMessageId)
    rememberScroll(true)
    setPending(old => old.some(item => item.clientMessageId === intent.clientMessageId)
      ? old.map(item => item.clientMessageId === intent.clientMessageId ? { ...item, status: 'sending', error: undefined } : item)
      : [...old, { ...intent, status: 'sending', error: undefined }])
    try {
      const message = await api<Message>(path, { method: 'POST', body: { content: intent.content, clientMessageId: intent.clientMessageId }, signal: controller.signal })
      if (controller.signal.aborted) return
      rememberScroll(true)
      setMessages(old => mergeMessages(old, [message]))
      setPending(old => old.filter(item => item.clientMessageId !== intent.clientMessageId))
    } catch (failure) {
      if (!controller.signal.aborted && !isAborted(failure)) {
        rememberScroll(false)
        setPending(old => old.map(item => item.clientMessageId === intent.clientMessageId ? { ...item, status: 'failed', error: errorText(failure) } : item))
      }
    } finally { sending.current.delete(intent.clientMessageId) }
  }
  function submit(event?: FormEvent) {
    event?.preventDefault()
    if (composing.current || !loaded) return
    const content = draftValue.current
    if (!content.trim() || content.length > 2000 || content.includes('\0')) { setInputError('Nhập từ 1 đến 2.000 ký tự, không chỉ khoảng trắng và không chứa ký tự null.'); return }
    // Clear synchronously: two submit events cannot create two intentions from one draft.
    draftValue.current = ''; setDraft(''); setInputError('')
    void send({ clientMessageId: crypto.randomUUID(), content, status: 'sending' })
  }
  function keyDown(event: KeyboardEvent<HTMLTextAreaElement>) {
    if (event.key === 'Enter' && !event.shiftKey && !event.nativeEvent.isComposing && !composing.current && event.keyCode !== 229) {
      event.preventDefault(); submit()
    }
  }
  const confirmedKeys = new Set(messages.map(message => `${message.sender.id}:${message.clientMessageId}`))
  // Pending rows are local attempts, never fabricated server messages.
  return <section className="chat-panel" aria-label="Trò chuyện">
    <p aria-label="Presence trong phòng" className="presence-summary">{online === null ? "Chưa xác định trạng thái online trong phòng." : `Đang ở trong phòng (${online.length}): ${online.map(user => user.username).join(", ")}`}</p>
    <div className="history-controls">
      {locating && <p role="status">Đang tìm tin nhắn được nhắc…</p>}
      {targetError && <p role="alert" className="error">{targetError} <button onClick={() => setTargetRetry(value => value + 1)}>Tìm lại tin nhắn</button></p>}
      {syncBusy && <p role="status">Đang đồng bộ tin nhắn…</p>}
      {syncError && <p role="alert" className="error">{syncError} <button disabled={syncBusy} onClick={() => synchronizer.current?.retry()}>Thử lại đồng bộ</button></p>}
      {(cursor || !loaded) && <button disabled={loading || locating} onClick={() => void loadHistory()}>{loading ? 'Đang tải tin…' : loaded ? 'Tải tin cũ hơn' : 'Thử lại lịch sử'}</button>}
      {error && <p role="alert" className="error">{error} {loaded && <button disabled={loading} onClick={() => void loadHistory()}>Thử lại lịch sử</button>}</p>}
    </div>
    <div className="message-list" ref={scroll} role="region" aria-label="Lịch sử tin nhắn" tabIndex={0} onScroll={() => { if (nearBottom()) setUnseen(false) }}>
      {loaded && !messages.length && !pending.length && <div className="chat-empty"><span className="welcome-icon"><Icon name="chat" size={30} /></span><h2>Một lời chào, một khởi đầu mới.</h2><p className="muted">Chưa có tin nhắn. Bắt đầu cuộc trò chuyện.</p></div>}
      {loading && !loaded && <Skeleton label="Đang tải lịch sử tin nhắn…" />}
      <ol>{messages.map((message, index) => {
        const previous = messages[index - 1]
        const date = new Date(message.createdAtUtc)
        const sameDay = previous && new Date(previous.createdAtUtc).toDateString() === date.toDateString()
        const grouped = sameDay && previous.sender.id === message.sender.id && date.getTime() - new Date(previous.createdAtUtc).getTime() < 300_000
        return <Fragment key={message.id}>{!sameDay && <li className="date-separator"><span>{date.toLocaleDateString('vi-VN', { day: 'numeric', month: 'long', year: 'numeric' })}</span></li>}
          <li data-message-key={message.id} tabIndex={-1} className={`message${targetId === message.id ? ' message-target' : ''}${message.sender.id === session?.user.id ? ' message-own' : ''}${grouped ? ' message-grouped' : ''}`}>
            <div className="message-avatar"><Avatar name={message.sender.username} /></div><div className="message-body"><header className={grouped ? 'sr-only' : ''}><strong>{message.sender.username}</strong>{message.sender.id === session?.user.id && <span className="you-label">bạn</span>}<time title={date.toLocaleString('vi-VN')} dateTime={message.createdAtUtc}>{date.toLocaleTimeString('vi-VN', { hour: '2-digit', minute: '2-digit' })}</time></header>
            <p className="message-content"><MessageText content={message.content} /></p><small className="message-saved"><Icon name="check" size={12} />Đã lưu</small></div>
          </li></Fragment>
      })}</ol>
      <ol aria-label="Tin đang gửi hoặc thất bại">{pending.filter(item => !confirmedKeys.has(`${session?.user.id}:${item.clientMessageId}`)).map(item => <li key={item.clientMessageId} data-message-key={item.clientMessageId} className="message pending-message">
        <div className="message-avatar"><Avatar name={session?.user.username ?? "Bạn"} /></div><div className="message-body"><strong>Bạn</strong><p className="message-content"><MessageText content={item.content} /></p>
        {item.status === 'sending' ? <small role="status">Đang gửi…</small> : <><p role="alert">Gửi chưa được xác nhận. {item.error}</p><button onClick={() => void send(item)}>Thử gửi lại</button></>}</div>
      </li>)}</ol>
    </div>
    {unseen && <button className="new-messages" onClick={() => { if (scroll.current) scroll.current.scrollTop = scroll.current.scrollHeight; setUnseen(false) }}>Có tin mới · Xuống cuối</button>}
    <p role="status" className="muted typing-indicator">{typingNames.length ? `${typingNames.join(", ")} đang gõ…` : ""}</p>
    <form onSubmit={submit} className="composer">
      <label htmlFor={`compose-${roomId}`}>Tin nhắn</label>
      <textarea id={`compose-${roomId}`} value={draft} maxLength={2000} rows={2} placeholder="Viết một tin nhắn…" disabled={!loaded} onChange={event => { draftValue.current = event.target.value; setDraft(event.target.value); typing.current?.edit(event.target.value) }} onKeyDown={keyDown} onCompositionStart={() => { composing.current = true }} onCompositionEnd={() => { composing.current = false }} aria-describedby={`compose-help-${roomId}`} />
      <div className="composer-footer"><small id={`compose-help-${roomId}`}>Enter để gửi · Shift+Enter để xuống dòng · {draft.length}/2.000</small>
      {inputError && <p role="alert" className="error">{inputError}</p>}
      <Button type="submit" variant="primary" disabled={!loaded || !draft.trim()}><Icon name="send" size={17} />Gửi tin</Button></div>
    </form>
  </section>
}
