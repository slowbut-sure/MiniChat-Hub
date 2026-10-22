import { useEffect, useEffectEvent, useState, useSyncExternalStore } from 'react'
import { Link, NavLink, Outlet, useLocation, useNavigate } from 'react-router'
import { clearSession, useSession } from '../lib/session'
import { usePage } from '../lib/usePage'
import type { Room } from '../lib/types'
import { ChatConnection } from '../lib/realtime'
import { RealtimeContext } from '../lib/realtimeContext'
import NotificationBell from './NotificationBell'
import { Avatar, Brand, Button, ConnectionStatus, Skeleton } from '../components/ui'
import { Icon } from '../components/Icon'
import { Modal } from '../components/Modal'
import { useMedia } from '../lib/useMedia'


function JoinedRooms() {
  const page = usePage<Room>('/api/rooms/mine')
  return <><Button variant="ghost" className="refresh-rooms" aria-label="Làm mới phòng của tôi" disabled={page.loading} onClick={() => void page.refresh()}><Icon name="refresh" size={15} /> Làm mới</Button><nav aria-label="Phòng đã tham gia" className="room-links">
    {page.items.map(room => <NavLink key={room.id} to={`/chat/rooms/${room.id}`}><Icon name={room.visibility === 'private' ? 'lock' : 'hash'} size={18} /><span className="room-link-name" title={room.name}>{room.name}</span></NavLink>)}
  </nav>
    {page.loading && <Skeleton label="Đang tải phòng…" />}
    {!page.loading && !page.error && !page.items.length && <p className="muted">Bạn chưa tham gia phòng nào.</p>}
    {page.error && <div role="alert"><p>{page.error}</p><button onClick={() => void page.retry()}>Thử lại danh sách</button></div>}
    {page.cursor && !page.error && <button disabled={page.loading} onClick={() => void page.more()}>Tải thêm phòng</button>}
  </>
}
export default function ChatLayout() {
  const { session } = useSession()
  const [revision, setRevision] = useState(0)
  const [drawer, setDrawer] = useState(false)
  const mobile = useMedia('(max-width: 760px)')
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
  const sidebar = <div className="sidebar-inner" onClick={event => { if ((event.target as HTMLElement).closest('a')) setDrawer(false) }}>
    <Link to="/chat" className="brand-link"><Brand /></Link>
    <Link className="button primary wide" to="/chat/new"><Icon name="plus" size={18} />Tạo phòng mới</Link>
    <NavLink className="explore-link" to="/chat/explore"><Icon name="search" size={18} />Khám phá phòng<Icon name="arrow" size={16} /></NavLink>
    <div className="sidebar-heading"><h2>PHÒNG CỦA BẠN</h2><span aria-hidden="true">#</span></div>
    <div className="sidebar-scroll"><JoinedRooms key={revision} /></div>
    <div className="sidebar-note"><Icon name="shield" size={16} /><span>Không gian riêng cho nhóm bạn.</span></div>
    <div className="account"><Avatar name={session?.user.username ?? ''} /><div><strong title={session?.user.username}>{session?.user.username}</strong><small>Đã đăng nhập</small></div><Button variant="ghost" onClick={() => clearSession()} aria-label="Đăng xuất"><Icon name="logout" size={18} /></Button></div>
  </div>
  return <RealtimeContext.Provider value={connection}><div className="workspace">
    <a className="skip-link" href="#room-content">Đến nội dung phòng</a>
    {mobile ? drawer && <Modal title="Phòng của bạn" drawer side="left" onClose={() => setDrawer(false)}>{sidebar}</Modal> : <aside className="sidebar" aria-label="Điều hướng phòng">{sidebar}</aside>}
    <div className="workspace-main"><header className="topbar">
      <div className="topbar-title">{mobile && <Button variant="ghost" aria-label="Mở danh sách phòng" onClick={() => setDrawer(true)}><Icon name="menu" /></Button>}<Icon name="chat" size={18} /><span>Không gian trò chuyện</span></div>
      <div className="topbar-actions"><ConnectionStatus status={status} retry={() => void connection.start()} /><NotificationBell connection={connection} /></div>
    </header>
      {status === 'Reconnecting' && <div className="reconnect-banner" role="status">Đang kết nối lại · Tin nhắn sẽ được đồng bộ khi kết nối trở lại.</div>}
      <main id="room-content" tabIndex={-1}><Outlet context={() => setRevision(value => value + 1)} /></main>
    </div>
  </div></RealtimeContext.Provider>
}
export function Welcome() { return <section className="welcome"><span className="welcome-icon"><Icon name="chat" size={36} /></span><p className="eyebrow">CHÀO MỪNG ĐẾN MINICHAT HUB</p><h1>Mỗi ý tưởng hay<br />bắt đầu từ một lời chào.</h1><p className="muted">Chọn một phòng để tiếp tục trò chuyện, khám phá cộng đồng hoặc tạo không gian dành riêng cho nhóm bạn.</p><div className="actions"><Link className="primary button" to="/chat/explore"><Icon name="search" size={18} />Khám phá phòng</Link><Link className="button" to="/chat/new"><Icon name="plus" size={18} />Tạo phòng mới</Link></div><div className="welcome-features"><span><Icon name="hash" /> Phòng chung</span><span><Icon name="lock" /> Không gian riêng</span><span><Icon name="bell" /> Nhắc tên bạn bè</span></div></section> }
