import { useEffect, useRef, useState } from 'react'
import type { FormEvent } from 'react'
import { Link, Navigate, useNavigate, useSearchParams } from 'react-router'
import { api, errorText, isAborted } from '../lib/api'
import { startSession, useSession } from '../lib/session'
import { Brand, Button, Input } from '../components/ui'
import { Icon } from '../components/Icon'
import type { Account, Session } from '../lib/types'

export default function AuthPage({ register = false }: { register?: boolean }) {
  const { session, expired } = useSession()
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const navigate = useNavigate()
  const [search] = useSearchParams()
  const pending = useRef<AbortController | null>(null)
  useEffect(() => () => pending.current?.abort(), [])
  if (session) return <Navigate to="/chat" replace />
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (busy) return
    const form = new FormData(event.currentTarget)
    const username = String(form.get('username') ?? '')
    const password = String(form.get('password') ?? '')
    if (!/^[A-Za-z0-9_]{3,32}$/.test(username)) { setError('Tên đăng nhập cần 3–32 ký tự: chữ cái tiếng Anh, số hoặc dấu gạch dưới.'); return }
    if (!password || (register && (password.length < 12 || password.length > 128 || !/\p{L}/u.test(password) || !/\d/.test(password)))) {
      setError(register ? 'Mật khẩu cần 12–128 ký tự, gồm ít nhất một chữ cái và một chữ số.' : 'Vui lòng nhập mật khẩu.'); return
    }
    setBusy(true); setError('')
    const controller = new AbortController()
    pending.current = controller
    try {
      if (register) {
        await api<Account>('/api/auth/register', { method: 'POST', body: { username, password }, anonymous: true, signal: controller.signal })
        if (controller.signal.aborted) return
        navigate('/login?registered=1', { replace: true })
      } else {
        const result = await api<Session>('/api/auth/login', { method: 'POST', body: { username, password }, anonymous: true, signal: controller.signal })
        if (controller.signal.aborted) return
        startSession(result)
      }
    } catch (failure) { if (!isAborted(failure) && !controller.signal.aborted) setError(errorText(failure)) }
    finally { if (!controller.signal.aborted) setBusy(false) }
  }
  return <main className="auth-shell">
    <section className="auth-story"><Link className="brand-link" to="/login"><Brand /></Link>
      <div><p className="eyebrow">KHÔNG GIAN CỦA NHÓM BẠN</p><h1>Kết nối nhóm.<br />Bắt đầu từ một<br /><em>cuộc trò chuyện.</em></h1>
        <p className="story-copy">Tìm phòng chung, tạo không gian riêng và cùng xây dựng những ý tưởng mới.</p></div>
      <div className="auth-details"><span><Icon name="hash" /> Phòng cho mọi ý tưởng</span><span><Icon name="lock" /> Không gian cho nhóm bạn</span><span><Icon name="chat" /> Trò chuyện, luôn liền mạch</span></div></section>
    <section className="auth-panel" aria-labelledby="auth-title"><p className="eyebrow">CHÀO MỪNG BẠN</p>
      <h2 id="auth-title">{register ? 'Tạo tài khoản' : 'Đăng nhập'}</h2>
      <p className="muted">{register ? 'Chọn tên để mọi người dễ dàng tìm thấy bạn.' : 'Tiếp tục với không gian của bạn.'}</p>
      {!register && search.has('registered') && <p role="status" className="notice">Tạo tài khoản thành công. Hãy đăng nhập.</p>}
      {expired && !register && <p role="status" className="notice">Phiên đăng nhập đã hết hạn. Vui lòng đăng nhập lại.</p>}
      <form onSubmit={submit} noValidate aria-busy={busy}>
        <label htmlFor="username">Tên đăng nhập</label><Input id="username" name="username" autoComplete="username" maxLength={32} required aria-describedby="username-help" />
        <small id="username-help">3–32 ký tự: a–z, A–Z, 0–9 hoặc dấu _.</small>
        <label htmlFor="password">Mật khẩu</label><Input id="password" name="password" type="password" autoComplete={register ? 'new-password' : 'current-password'} maxLength={128} required aria-describedby={register ? 'password-help' : undefined} />
        {register && <small id="password-help">12–128 ký tự, gồm chữ cái và chữ số.</small>}
        {error && <p role="alert" className="error">{error}</p>}
        <Button type="submit" variant="primary" className="wide" disabled={busy}>{busy ? 'Đang xử lý…' : register ? 'Tạo tài khoản' : 'Đăng nhập'}</Button>
      </form>
      <p>{register ? 'Đã có tài khoản? ' : 'Chưa có tài khoản? '}<Link to={register ? '/login' : '/register'}>{register ? 'Đăng nhập' : 'Đăng ký ngay'}</Link></p>
      <p className="session-note">Phiên chỉ được giữ trong bộ nhớ. Tải lại trang hoặc đóng tab sẽ cần đăng nhập lại.</p>
    </section>
  </main>
}
