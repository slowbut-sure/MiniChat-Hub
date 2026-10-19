import { useEffect, useRef, useState } from 'react'
import { useNavigate } from 'react-router'
import { api, ApiError, errorText } from '../lib/api'
import { Notifications, emptyNotifications } from '../lib/notifications'
import type { ChatConnection } from '../lib/realtime'
import type { Notification, Room } from '../lib/types'

export default function NotificationBell({ connection }: { connection: Pick<ChatConnection, 'onNotification' | 'onNotificationRead' | 'onRevoked' | 'listen' | 'getSnapshot'> }) {
  const [state, setState] = useState(emptyNotifications)
  const [open, setOpen] = useState(false)
  const [error, setError] = useState('')
  const [opening, setOpening] = useState(false)
  const store = useRef<Notifications | null>(null)
  const request = useRef<AbortController | null>(null)
  const navigate = useNavigate()
  useEffect(() => {
    const notifications = new Notifications(setState)
    store.current = notifications
    const off = connection.onNotification(notifications.created)
    const offRead = connection.onNotificationRead(notifications.changed)
    const offRevoked = connection.onRevoked(notifications.revoked)
    const offStatus = connection.listen(() => { if (connection.getSnapshot() === 'Connected') notifications.refresh() })
    notifications.refresh()
    return () => { off(); offRead(); offRevoked(); offStatus(); notifications.dispose(); request.current?.abort() }
  }, [connection])
  async function visit(item: Notification) {
    if (request.current && !request.current.signal.aborted) return
    const controller = new AbortController(); request.current = controller
    setOpening(true); setError('')
    try {
      await api<Room>(`/api/rooms/${item.roomId}`, { signal: controller.signal })
      if (controller.signal.aborted) return
      await store.current?.mark(item.id)
      if (controller.signal.aborted) return
      navigate(`/chat/rooms/${item.roomId}?messageId=${encodeURIComponent(item.messageId)}`)
      setOpen(false)
    } catch (failure) {
      if (!controller.signal.aborted) setError(failure instanceof ApiError && [403, 404].includes(failure.status) ? 'Bạn không còn quyền truy cập phòng hoặc phòng không tồn tại.' : errorText(failure))
    } finally { controller.abort(); if (request.current === controller) setOpening(false) }
  }
  return <div className="notification-box">
    <button aria-label="Thông báo" aria-expanded={open} aria-controls="notification-panel" onClick={() => setOpen(value => !value)}><svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.6" aria-hidden="true"><path d="M18 8a6 6 0 0 0-12 0c0 7-3 7-3 9h18c0-2-3-2-3-9M10 21h4" /></svg>Thông báo <span aria-label="Số thông báo chưa đọc">{state.count ?? '…'}</span></button>
    {open && <section id="notification-panel" aria-label="Danh sách thông báo" className="notification-panel" onKeyDown={event => { if (event.key === 'Escape') setOpen(false) }}>
      <h2>Thông báo</h2><div className="actions"><button disabled={state.busy || state.count === 0} onClick={() => void store.current?.mark()}>Đọc tất cả</button><button disabled={state.loading} onClick={() => store.current?.refresh()}>Làm mới thông báo</button><button onClick={() => setOpen(false)}>Đóng</button></div>
      {(state.error || error) && <p role="alert" className="error">{error || state.error}</p>}
      {state.loading && <p role="status">Đang tải thông báo…</p>}
      {!state.loading && !state.error && !state.items.length && <p>Chưa có thông báo.</p>}
      <ul>{state.items.map(item => <li key={item.id} className={item.readAtUtc ? '' : 'notification-unread'}>
        <button disabled={opening} onClick={() => void visit(item)}>Bạn được nhắc trong phòng · {new Date(item.createdAtUtc).toLocaleString('vi-VN')}</button>
        <p>{item.preview ?? 'Preview không khả dụng. Mở phòng để kiểm tra quyền truy cập.'}</p>
        {item.readAtUtc ? <small>Đã đọc</small> : <button disabled={state.busy} onClick={() => void store.current?.mark(item.id)}>Đánh dấu đã đọc</button>}
      </li>)}</ul>
      {state.cursor && <button disabled={state.loading} onClick={() => store.current?.more()}>Tải thêm thông báo</button>}
    </section>}
  </div>
}
