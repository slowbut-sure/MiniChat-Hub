import type { ButtonHTMLAttributes, InputHTMLAttributes, ReactNode } from 'react'
import { Icon } from './Icon'
import type { ConnectionStatus as Status } from '../lib/realtime'

export function Button({ variant = 'secondary', className = '', type = 'button', ...props }: ButtonHTMLAttributes<HTMLButtonElement> & { variant?: 'primary' | 'secondary' | 'ghost' | 'danger' }) {
  return <button type={type} className={`ui-button ${variant} ${className}`} {...props} />
}
export function Input(props: InputHTMLAttributes<HTMLInputElement>) { return <input {...props} /> }
export function Avatar({ name, small = false }: { name: string; small?: boolean }) {
  const tone = [...name].reduce((sum, char) => sum + char.charCodeAt(0), 0) % 4
  return <span className={`avatar avatar-${tone}${small ? ' avatar-small' : ''}`} aria-hidden="true">{name.slice(0, 2).toUpperCase()}</span>
}
export function Badge({ children }: { children: ReactNode }) { return <span className="badge">{children}</span> }
export function Brand() { return <span className="brand"><span className="brand-mark"><Icon name="chat" size={22} /></span><span>MiniChat <b>Hub</b><small>KHÔNG GIAN KẾT NỐI</small></span></span> }
export function ConnectionStatus({ status, retry }: { status: Status; retry: () => void }) {
  const labels = { Connected: 'Đã kết nối', Connecting: 'Đang kết nối', Reconnecting: 'Đang kết nối lại', Disconnected: 'Mất kết nối' }
  return <div className="connection-wrap"><span className={`connection connection-${status.toLowerCase()}`} role="status" aria-label="Trạng thái kết nối"><i aria-hidden="true" />{labels[status]}</span>{status === 'Disconnected' && <Button variant="ghost" onClick={retry}>Kết nối lại</Button>}</div>
}
export function Skeleton({ label }: { label: string }) { return <div className="skeleton-block" role="status"><span className="sr-only">{label}</span><i /><i /><i /></div> }
