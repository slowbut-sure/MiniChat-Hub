import { useSyncExternalStore } from 'react'
import type { Session } from './types'

let state: { session: Session | null; expired: boolean } = { session: null, expired: false }
let timer: ReturnType<typeof setTimeout> | undefined
const listeners = new Set<() => void>()
const emit = () => listeners.forEach(listener => listener())
export function clearSession(expired = false) {
  clearTimeout(timer)
  state = { session: null, expired }
  emit()
}
export function startSession(session: Session) {
  const remaining = Date.parse(session.expiresAtUtc) - Date.now()
  if (!Number.isFinite(remaining) || remaining <= 0) { clearSession(true); return }
  clearTimeout(timer)
  state = { session, expired: false }
  timer = setTimeout(() => clearSession(true), Math.min(remaining, 2_147_483_647))
  emit()
}
export function currentSession() {
  if (state.session && Date.parse(state.session.expiresAtUtc) <= Date.now()) clearSession(true)
  return state.session
}
export function subscribeSession(listener: () => void) {
  listeners.add(listener)
  return () => { listeners.delete(listener) }
}
export function useSession() { return useSyncExternalStore(subscribeSession, () => state) }
// Re-check after a sleeping/background tab resumes; no storage or cross-tab token sharing.
window.addEventListener('focus', currentSession)
document.addEventListener('visibilitychange', () => { if (!document.hidden) currentSession() })
