import { useEffect, useRef, useState } from 'react'
import type { FormEvent } from 'react'
import { useNavigate, useParams, useSearchParams, useLocation } from 'react-router'
import { api, errorText, isAborted } from '../lib/api'
import { useSession } from '../lib/session'
import { usePage } from '../lib/usePage'
import { useRoomsChanged } from '../lib/roomContext'
import type { Room, Member } from '../lib/types'
import RoomChat from './RoomChat'

function Members({ roomId }: { roomId: string }) {
  const page = usePage<Member>(`/api/rooms/${roomId}/members`)
  return <section aria-labelledby="members-title" className="members"><h2 id="members-title">Thành viên</h2>
    <button disabled={page.loading} onClick={() => void page.refresh()}>Làm mới thành viên</button><ul>{page.items.map(member => <li key={member.userId}><span className="avatar" aria-hidden="true">{member.username[0].toUpperCase()}</span><span>{member.username}</span></li>)}</ul>
    {page.loading && <p role="status">Đang tải thành viên…</p>}
    {!page.loading && !page.error && !page.items.length && <p>Chưa có thành viên.</p>}
    {page.error && <div role="alert" className="error">{page.error} <button onClick={() => void page.retry()}>Thử lại thành viên</button></div>}
    {page.cursor && !page.error && <button disabled={page.loading} onClick={() => void page.more()}>Thêm thành viên khác</button>}
  </section>
}
function RoomContent({ roomId, targetId, targetVisit }: { roomId: string; targetId: string | null; targetVisit: string }) {
  const { session } = useSession()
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
    try { await api<void>(`/api/rooms/${roomId}/members`, { method: 'POST', body: { username } }); setMembersVersion(value => value + 1); setNotice('Đã thêm thành viên.'); form.reset() }
    catch (failure) { setError(errorText(failure)) } finally { pending.current = false; setBusy(false) }
  }
  if (!room) return <section className="page">{error ? <div role="alert" className="error">{error} <button onClick={() => { setError(''); setRetry(value => value + 1) }}>Thử lại phòng</button></div> : <p role="status">Đang tải thông tin phòng…</p>}</section>
  const owner = room.ownerId === session?.user.id
  return <section className="page"><div className="room-heading"><div><p className="eyebrow">{room.visibility === 'private' ? 'PHÒNG RIÊNG TƯ' : 'PHÒNG CÔNG KHAI'}</p><h1>{room.name}</h1><p className="muted">{room.description || 'Chưa có mô tả.'}</p></div>
    {!owner && <button disabled={busy} onClick={() => setConfirmLeave(true)}>Rời phòng</button>}</div>
    {confirmLeave && <div className="notice"><p>Rời phòng này? Bạn sẽ mất quyền truy cập cho tới khi tham gia lại.</p><div className="actions"><button disabled={busy} onClick={() => void leave()}>{busy ? 'Đang rời…' : 'Xác nhận rời phòng'}</button><button disabled={busy} onClick={() => setConfirmLeave(false)}>Hủy</button></div></div>}
    {error && <p role="alert" className="error">{error}</p>}{notice && <p role="status" className="notice">{notice}</p>}
    <div className="room-columns"><RoomChat roomId={roomId} targetId={targetId} targetVisit={targetVisit} />
      <div><Members key={membersVersion} roomId={roomId} />
        {owner && room.visibility === 'private' && <form className="invite" onSubmit={addMember}><label htmlFor="member-name">Thêm bằng tên đăng nhập</label><input id="member-name" name="member" disabled={busy} maxLength={32} required autoComplete="off" /><button disabled={busy}>{busy ? 'Đang xử lý…' : 'Thêm thành viên'}</button></form>}
        {owner && <p className="muted">Bạn là chủ phòng. Bản đầu chưa hỗ trợ chuyển chủ hoặc rời phòng của mình.</p>}
      </div></div>
  </section>
}
export default function RoomPage() {
  const { roomId = '' } = useParams()
  const [query] = useSearchParams()
  const location = useLocation()
  return <RoomContent key={roomId} roomId={roomId} targetId={query.get('messageId')} targetVisit={location.key} />
}
