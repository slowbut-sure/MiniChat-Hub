import { useRef, useState } from 'react'
import type { FormEvent } from 'react'
import { Link, useNavigate } from 'react-router'
import { api, errorText } from '../lib/api'
import { usePage } from '../lib/usePage'
import type { Room } from '../lib/types'
import { useRoomsChanged } from '../lib/roomContext'
import { Button, Input, Skeleton } from '../components/ui'
import { Icon } from '../components/Icon'
import { Modal } from '../components/Modal'

export function ExploreRooms() {
  const page = usePage<Room>('/api/rooms/public')
  const [busy, setBusy] = useState<string | null>(null)
  const [error, setError] = useState('')
  const pending = useRef(false)
  const changed = useRoomsChanged()
  const navigate = useNavigate()
  const [query, setQuery] = useState('')
  const visible = page.items.filter(room => `${room.name} ${room.description ?? ''}`.toLocaleLowerCase().includes(query.trim().toLocaleLowerCase()))
  async function join(room: Room) {
    if (pending.current) return
    pending.current = true
    setBusy(room.id); setError('')
    try { await api<void>(`/api/rooms/${room.id}/join`, { method: 'POST' }); changed(); navigate(`/chat/rooms/${room.id}`) }
    catch (failure) { setError(errorText(failure)) } finally { pending.current = false; setBusy(null) }
  }
  return <section className="page"><p className="eyebrow">CỘNG ĐỒNG</p><h1>Khám phá phòng</h1><p className="muted">Những không gian công khai bạn có thể tham gia.</p>
    {error && <p role="alert" className="error">{error}</p>}
    <label htmlFor="room-search">Lọc phòng công khai đã tải</label><Input id="room-search" type="search" value={query} onChange={event => setQuery(event.target.value)} />
    <p className="muted">Tìm theo tên hoặc mô tả trong các phòng đã tải. Dùng Tải thêm để mở rộng kết quả.</p>
    <button disabled={page.loading || busy !== null} onClick={() => void page.refresh()}>Làm mới phòng công khai</button>
    {query.trim() && !visible.length && !page.loading && <p role="status">Không có kết quả trong các phòng đã tải.</p>}
    <div className="room-grid">{visible.map(room => <article className="room-card" key={room.id}><span className="room-symbol"><Icon name="hash" size={24} /></span><h2>{room.name}</h2><p className="muted">{room.description || 'Chưa có mô tả.'}</p>
      {room.isMember ? <Link className="button" to={`/chat/rooms/${room.id}`}>Mở phòng</Link> : <button disabled={busy !== null} onClick={() => void join(room)}>{busy === room.id ? 'Đang tham gia…' : 'Tham gia phòng'}</button>}</article>)}</div>
    {page.loading && <Skeleton label="Đang tải phòng công khai…" />}
    {!page.loading && !page.error && !page.items.length && <p className="empty">Chưa có phòng công khai. Bạn có thể tạo phòng đầu tiên.</p>}
    {page.error && <div role="alert" className="error">{page.error} <button onClick={() => void page.retry()}>Thử lại</button></div>}
    {page.cursor && !page.error && <button disabled={page.loading} onClick={() => void page.more()}>Tải thêm</button>}
  </section>
}
export function CreateRoom() {
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const pending = useRef(false)
  const changed = useRoomsChanged()
  const navigate = useNavigate()
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (pending.current) return
    const data = new FormData(event.currentTarget)
    const name = String(data.get('name') ?? '').trim()
    if (!name) { setError('Vui lòng nhập tên phòng.'); return }
    pending.current = true
    setBusy(true); setError('')
    try {
      const room = await api<Room>('/api/rooms', { method: 'POST', body: { name, description: String(data.get('description') ?? ''), visibility: data.get('visibility') } })
      changed(); navigate(`/chat/rooms/${room.id}`)
    } catch (failure) { setError(errorText(failure)) } finally { pending.current = false; setBusy(false) }
  }
  return <Modal title="Tạo phòng" onClose={() => { if (!busy) navigate('/chat') }}><p className="eyebrow">KHỞI ĐẦU MỚI</p><p className="muted">Bạn sẽ là chủ phòng và thành viên đầu tiên.</p><form onSubmit={submit}>
    <label htmlFor="room-name">Tên phòng</label><Input id="room-name" name="name" disabled={busy} maxLength={100} required />
    <label htmlFor="description">Mô tả (không bắt buộc)</label><textarea id="description" name="description" disabled={busy} maxLength={500} rows={3} />
    <label htmlFor="visibility">Quyền truy cập</label><select id="visibility" name="visibility" disabled={busy}><option value="public">Công khai — ai cũng có thể tham gia</option><option value="private">Riêng tư — chủ phòng thêm thành viên</option></select>
    {error && <p role="alert" className="error">{error}</p>}<div className="form-actions"><Button disabled={busy} onClick={() => navigate('/chat')}>Hủy</Button><Button type="submit" variant="primary" disabled={busy}>{busy ? 'Đang tạo…' : 'Tạo phòng'}</Button></div>
  </form></Modal>
}

