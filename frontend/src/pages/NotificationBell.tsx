import { useEffect, useRef, useState } from 'react'
import { useNavigate } from 'react-router'
import { api, ApiError, errorText } from '../lib/api'
import { Notifications, emptyNotifications } from '../lib/notifications'
import type { ChatConnection } from '../lib/realtime'
import { Icon } from '../components/Icon'
import { Skeleton } from '../components/ui'
import type { Notification, Room } from '../lib/types'

export default function NotificationBell({ connection }: { connection: Pick<ChatConnection, 'onNotification' | 'onNotificationRead' | 'onRevoked' | 'listen' | 'getSnapshot'> }) {
  const [state, setState] = useState(emptyNotifications)
  const container = useRef<HTMLDivElement>(null)
  const trigger = useRef<HTMLButtonElement>(null)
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
  useEffect(() => {
    if (!open) return
    const escape = (event: KeyboardEvent) => { if (event.key === 'Escape') { setOpen(false); trigger.current?.focus() } }
    const outside = (event: PointerEvent) => { if (event.target instanceof Node && !container.current?.contains(event.target)) setOpen(false) }
    document.addEventListener('keydown', escape)
    document.addEventListener('pointerdown', outside)
    return () => { document.removeEventListener('keydown', escape); document.removeEventListener('pointerdown', outside) }
  }, [open])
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
  return <div className="notification-box" ref={container}>
    <button ref={trigger} className="notification-trigger" aria-label="Thông báo" aria-expanded={open} aria-controls="notification-panel" onClick={() => setOpen(value => !value)}><Icon name="bell" size={18} />Thông báo <span className="notification-count" aria-label="Số thông báo chưa đọc">{state.count ?? '…'}</span></button>
    {open && <section id="notification-panel" aria-label="Danh sách thông báo" className="notification-panel" onKeyDown={event => { if (event.key === 'Escape') setOpen(false) }}>
      <h2>Thông báo</h2><div className="actions"><button disabled={state.busy || state.count === 0} onClick={() => void store.current?.mark()}>Đọc tất cả</button><button disabled={state.loading} onClick={() => store.current?.refresh()}>Làm mới thông báo</button><button onClick={() => { setOpen(false); trigger.current?.focus() }}>Đóng</button></div>
      {(state.error || error) && <p role="alert" className="error">{error || state.error}</p>}
      {state.loading && <Skeleton label="Đang tải thông báo…" />}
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
