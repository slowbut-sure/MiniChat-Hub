import { useEffect, useRef, useState } from 'react'
import type { FormEvent } from 'react'
import { useNavigate, useParams, useSearchParams, useLocation } from 'react-router'
import { api, errorText, isAborted } from '../lib/api'
import { useSession } from '../lib/session'
import { usePage } from '../lib/usePage'
import { useRoomsChanged } from '../lib/roomContext'
import type { Room, Member } from '../lib/types'
import RoomChat from './RoomChat'
import { Avatar, Badge, Button, Input, Skeleton } from '../components/ui'
import { Icon } from '../components/Icon'
import { Modal } from '../components/Modal'
import { useMedia } from '../lib/useMedia'
import type { PresenceUser } from '../lib/presence'

function Members({ roomId, ownerId, online }: { roomId: string; ownerId: string; online: PresenceUser[] | null }) {
  const page = usePage<Member>(`/api/rooms/${roomId}/members`)
  return <section aria-labelledby="members-title" className="members"><h2 id="members-title">Thành viên</h2>
    <button disabled={page.loading} onClick={() => void page.refresh()}>Làm mới thành viên</button><ul>{page.items.map(member => <li key={member.userId}><Avatar name={member.username} /><div className="member-info"><strong title={member.username}>{member.username}</strong><small>{online === null ? "Đang xác định…" : online.some(user => user.userId === member.userId) ? "● Trong phòng" : "○ Ngoài phòng"}</small></div>{member.userId === ownerId && <Badge>Chủ phòng</Badge>}</li>)}</ul>
    {page.loading && <Skeleton label="Đang tải thành viên…" />}
    {!page.loading && !page.error && !page.items.length && <p>Chưa có thành viên.</p>}
    {page.error && <div role="alert" className="error">{page.error} <button onClick={() => void page.retry()}>Thử lại thành viên</button></div>}
    {page.cursor && !page.error && <button disabled={page.loading} onClick={() => void page.more()}>Thêm thành viên khác</button>}
  </section>
}
function RoomContent({ roomId, targetId, targetVisit }: { roomId: string; targetId: string | null; targetVisit: string }) {
  const { session } = useSession()
  const narrow = useMedia('(max-width: 1100px)')
  const [expanded, setExpanded] = useState(true)
  const [memberDrawer, setMemberDrawer] = useState(false)
  const [invite, setInvite] = useState(false)
  const [online, setOnline] = useState<PresenceUser[] | null>(null)
  const [room, setRoom] = useState<Room | null>(null)
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const [notice, setNotice] = useState('')
  const [membersVersion, setMembersVersion] = useState(0)
  const [retry, setRetry] = useState(0)
  const [confirmLeave, setConfirmLeave] = useState(false)
  const pending = useRef(false)
  const changed = useRoomsChanged()
  const navigate = useNavigate()
  useEffect(() => {
    const controller = new AbortController()
    void api<Room>(`/api/rooms/${roomId}`, { signal: controller.signal }).then(value => {
      if (!controller.signal.aborted) setRoom(value)
    }).catch(failure => { if (!isAborted(failure) && !controller.signal.aborted) setError(errorText(failure)) })
    return () => controller.abort()
  }, [roomId, retry])
  async function leave() {
    if (pending.current) return
    pending.current = true
    setBusy(true); setError('')
    try { await api<void>(`/api/rooms/${roomId}/membership`, { method: 'DELETE' }); changed(); navigate('/chat', { replace: true }) }
    catch (failure) { setError(errorText(failure)); changed() } finally { pending.current = false; setBusy(false) }
  }
  async function addMember(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (pending.current) return
    const form = event.currentTarget
    const username = String(new FormData(form).get('member') ?? '')
    if (!/^[A-Za-z0-9_]{3,32}$/.test(username)) { setError('Tên đăng nhập cần 3–32 chữ cái tiếng Anh, chữ số hoặc dấu _.'); return }
    pending.current = true
    setBusy(true); setError(''); setNotice('')
    try { await api<void>(`/api/rooms/${roomId}/members`, { method: 'POST', body: { username } }); setMembersVersion(value => value + 1); setNotice('Đã thêm thành viên.'); form.reset(); setInvite(false) }
    catch (failure) { setError(errorText(failure)) } finally { pending.current = false; setBusy(false) }
  }
  if (!room) return <section className="page">{error ? <div role="alert" className="error">{error} <button onClick={() => { setError(''); setRetry(value => value + 1) }}>Thử lại phòng</button></div> : <Skeleton label="Đang tải thông tin phòng…" />}</section>
  const owner = room.ownerId === session?.user.id
  const memberPanel = <><Members key={membersVersion} roomId={roomId} ownerId={room.ownerId} online={online} />{owner && <p className="member-note">Bạn là chủ phòng. Chỉ chủ phòng có thể mời thêm người vào phòng riêng tư.</p>}</>
  return <section className="room-page"><header className="room-heading"><div className="room-heading-name"><span className="room-header-icon"><Icon name={room.visibility === 'private' ? 'lock' : 'hash'} size={24} /></span><div><h1 title={room.name}>{room.name}</h1><p className="muted" title={room.description ?? ''}>{room.description || (room.visibility === 'private' ? 'Không gian riêng cho các thành viên được mời.' : 'Không gian trò chuyện chung của mọi người.')}</p></div></div>
    <div className="actions"><Badge>{room.visibility === 'private' ? 'Riêng tư' : 'Công khai'}</Badge>{owner && room.visibility === 'private' && <Button variant="ghost" onClick={() => setInvite(true)}><Icon name="plus" size={17} />Mời thành viên</Button>}<Button variant="ghost" aria-label="Xem thành viên" aria-expanded={narrow ? memberDrawer : expanded} onClick={() => narrow ? setMemberDrawer(true) : setExpanded(value => !value)}><Icon name="users" /></Button>{!owner && <Button variant="ghost" disabled={busy} onClick={() => setConfirmLeave(true)}>Rời phòng</Button>}</div></header>
    {error && !invite && !confirmLeave && <p role="alert" className="error room-alert">{error}</p>}{notice && <p role="status" className="notice room-alert">{notice}</p>}
    <div className={`room-columns${!narrow && expanded ? ' with-members' : ''}`}><RoomChat roomId={roomId} targetId={targetId} targetVisit={targetVisit} onPresence={setOnline} />
      {!narrow && expanded && <aside className="member-panel"><Button variant="ghost" className="panel-collapse" aria-label="Thu gọn thành viên" onClick={() => setExpanded(false)}><Icon name="close" size={16} /></Button>{memberPanel}</aside>}
    </div>
    {narrow && memberDrawer && <Modal title="Thành viên phòng" drawer onClose={() => setMemberDrawer(false)}>{memberPanel}</Modal>}
    {invite && <Modal title="Mời thành viên" onClose={() => setInvite(false)}><p className="muted">Thêm một người bạn vào {room.name} bằng tên đăng nhập của họ.</p><form className="invite" onSubmit={addMember}><label htmlFor="member-name">Thêm bằng tên đăng nhập</label><Input id="member-name" name="member" disabled={busy} maxLength={32} required autoComplete="off" placeholder="Ví dụ: ten_nguoi_dung" /><small>Nhập chính xác username, không cần ký tự @.</small>{error && <p role="alert" className="error">{error}</p>}<div className="form-actions"><Button disabled={busy} onClick={() => setInvite(false)}>Hủy</Button><Button type="submit" variant="primary" disabled={busy}>{busy ? 'Đang xử lý…' : 'Thêm thành viên'}</Button></div></form></Modal>}
    {confirmLeave && <Modal title="Rời phòng này?" onClose={() => setConfirmLeave(false)}><p className="muted">Bạn sẽ mất quyền truy cập cho tới khi tham gia lại.</p>{error && <p role="alert" className="error">{error}</p>}<div className="form-actions"><Button disabled={busy} onClick={() => setConfirmLeave(false)}>Hủy</Button><Button variant="danger" disabled={busy} onClick={() => void leave()}>{busy ? 'Đang rời…' : 'Xác nhận rời phòng'}</Button></div></Modal>}
  </section>
}
export default function RoomPage() {
  const { roomId = '' } = useParams()
  const [query] = useSearchParams()
  const location = useLocation()
  return <RoomContent key={roomId} roomId={roomId} targetId={query.get('messageId')} targetVisit={location.key} />
}
