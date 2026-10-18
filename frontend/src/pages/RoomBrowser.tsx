import { useState } from 'react'
import type { FormEvent } from 'react'
import { Link, useNavigate } from 'react-router'
import { api, errorText } from '../lib/api'
import { usePage } from '../lib/usePage'
import type { Room } from '../lib/types'
import { useRoomsChanged } from '../lib/roomContext'

export function ExploreRooms() {
  const page = usePage<Room>('/api/rooms/public')
  const [busy, setBusy] = useState<string | null>(null)
  const [error, setError] = useState('')
  const changed = useRoomsChanged()
  const navigate = useNavigate()
  async function join(room: Room) {
    setBusy(room.id); setError('')
    try { await api<void>(`/api/rooms/${room.id}/join`, { method: 'POST' }); changed(); navigate(`/chat/rooms/${room.id}`) }
    catch (failure) { setError(errorText(failure)) } finally { setBusy(null) }
  }
  return <section className="page"><p className="eyebrow">CỘNG ĐỒNG</p><h1>Khám phá phòng</h1><p className="muted">Những không gian công khai bạn có thể tham gia.</p>
    {error && <p role="alert" className="error">{error}</p>}
    <div className="room-grid">{page.items.map(room => <article className="room-card" key={room.id}><span className="room-symbol" aria-hidden="true">#</span><h2>{room.name}</h2><p className="muted">{room.description || 'Chưa có mô tả.'}</p>
      {room.isMember ? <Link className="button" to={`/chat/rooms/${room.id}`}>Mở phòng</Link> : <button disabled={busy !== null} onClick={() => void join(room)}>{busy === room.id ? 'Đang tham gia…' : 'Tham gia phòng'}</button>}</article>)}</div>
    {page.loading && <p role="status">Đang tải phòng công khai…</p>}
    {!page.loading && !page.error && !page.items.length && <p className="empty">Chưa có phòng công khai. Bạn có thể tạo phòng đầu tiên.</p>}
    {page.error && <div role="alert" className="error">{page.error} <button onClick={() => void page.retry()}>Thử lại</button></div>}
    {page.cursor && !page.error && <button disabled={page.loading} onClick={() => void page.more()}>Tải thêm</button>}
  </section>
}
export function CreateRoom() {
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const changed = useRoomsChanged()
  const navigate = useNavigate()
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (busy) return
    const data = new FormData(event.currentTarget)
    const name = String(data.get('name') ?? '').trim()
    if (!name) { setError('Vui lòng nhập tên phòng.'); return }
    setBusy(true); setError('')
    try {
      const room = await api<Room>('/api/rooms', { method: 'POST', body: { name, description: String(data.get('description') ?? ''), visibility: data.get('visibility') } })
      changed(); navigate(`/chat/rooms/${room.id}`)
    } catch (failure) { setError(errorText(failure)) } finally { setBusy(false) }
  }
  return <section className="page narrow"><p className="eyebrow">KHỞI ĐẦU MỚI</p><h1>Tạo phòng</h1><p className="muted">Bạn sẽ là chủ phòng và thành viên đầu tiên.</p><form onSubmit={submit}>
    <label htmlFor="room-name">Tên phòng</label><input id="room-name" name="name" maxLength={100} required />
    <label htmlFor="description">Mô tả (không bắt buộc)</label><textarea id="description" name="description" maxLength={500} rows={3} />
    <label htmlFor="visibility">Quyền truy cập</label><select id="visibility" name="visibility"><option value="public">Công khai — ai cũng có thể tham gia</option><option value="private">Riêng tư — chủ phòng thêm thành viên</option></select>
    {error && <p role="alert" className="error">{error}</p>}<button className="primary" disabled={busy}>{busy ? 'Đang tạo…' : 'Tạo phòng'}</button>
  </form></section>
}

