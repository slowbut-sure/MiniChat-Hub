import { useEffect, useEffectEvent, useState, useSyncExternalStore } from 'react'
import { Link, NavLink, Outlet, useLocation, useNavigate } from 'react-router'
import { clearSession, useSession } from '../lib/session'
import { usePage } from '../lib/usePage'
import type { Room } from '../lib/types'
import { ChatConnection } from '../lib/realtime'
import { RealtimeContext } from '../lib/realtimeContext'


function JoinedRooms() {
  const page = usePage<Room>('/api/rooms/mine')
  return <><button disabled={page.loading} onClick={() => void page.refresh()}>Làm mới phòng của tôi</button><nav aria-label="Phòng đã tham gia" className="room-links">
    {page.items.map(room => <NavLink key={room.id} to={`/chat/rooms/${room.id}`}><span aria-hidden="true">{room.visibility === 'private' ? '◇' : '#'}</span>{room.name}</NavLink>)}
  </nav>
    {page.loading && <p role="status">Đang tải phòng…</p>}
    {!page.loading && !page.error && !page.items.length && <p className="muted">Bạn chưa tham gia phòng nào.</p>}
    {page.error && <div role="alert"><p>{page.error}</p><button onClick={() => void page.retry()}>Thử lại danh sách</button></div>}
    {page.cursor && !page.error && <button disabled={page.loading} onClick={() => void page.more()}>Tải thêm phòng</button>}
  </>
}
export default function ChatLayout() {
  const { session } = useSession()
  const [revision, setRevision] = useState(0)
  const [connection] = useState(() => new ChatConnection(session!))
  const status = useSyncExternalStore(connection.listen, connection.getSnapshot)
  const navigate = useNavigate()
  const location = useLocation()
  const revoked = useEffectEvent((roomId: string) => {
    setRevision(value => value + 1)
    if (location.pathname === `/chat/rooms/${roomId}`) navigate('/chat', { replace: true })
  })
  useEffect(() => {
    const off = connection.onRevoked(roomId => revoked(roomId))
    const release = connection.acquire()
    return () => { off(); release() }
  }, [connection])
  return <RealtimeContext.Provider value={connection}><div className="workspace">
    <a className="skip-link" href="#room-content">Đến nội dung phòng</a>
    <aside className="sidebar"><Link className="brand" to="/chat"><span className="brand-mark">m.</span> MiniChat Hub</Link>
      <NavLink className="explore-link" to="/chat/explore">Khám phá phòng <span aria-hidden="true">↗</span></NavLink>
      <div className="sidebar-heading"><h2>PHÒNG CỦA BẠN</h2><Link to="/chat/new" aria-label="Tạo phòng mới">＋</Link></div>
      <JoinedRooms key={revision} />
      <div className="account"><span className="avatar" aria-hidden="true">{session?.user.username.slice(0, 1).toUpperCase()}</span>
        <div><strong>{session?.user.username}</strong><small>Đã đăng nhập</small></div><button onClick={() => clearSession()} aria-label="Đăng xuất">Thoát</button></div>
    </aside>
    <div className="workspace-main"><header className="topbar"><span className="connection" role="status" aria-label="Trạng thái kết nối"><i />{status}</span>{status === 'Disconnected' && <button onClick={() => void connection.start()}>Kết nối lại</button>}<span className="notification" role="img" aria-label="Thông báo chưa được bật" title="Thông báo chưa được bật"><svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.6" aria-hidden="true"><path d="M18 8a6 6 0 0 0-12 0c0 7-3 7-3 9h18c0-2-3-2-3-9M10 21h4" /></svg><span>Thông báo · Sắp có</span></span></header>
      <main id="room-content" tabIndex={-1}><Outlet context={() => setRevision(value => value + 1)} /></main>
    </div>
  </div></RealtimeContext.Provider>
}
export function Welcome() { return <section className="welcome"><span className="welcome-icon" aria-hidden="true">#</span><p className="eyebrow">KHÔNG GIAN LÀM VIỆC</p><h1>Một chỗ cho những cuộc trò chuyện.</h1><p className="muted">Chọn một phòng ở sidebar, khám phá cộng đồng hoặc tạo phòng của riêng bạn.</p><div className="actions"><Link className="primary button" to="/chat/explore">Khám phá phòng</Link><Link className="button" to="/chat/new">Tạo phòng mới</Link></div></section> }


