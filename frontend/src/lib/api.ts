import { clearSession, currentSession } from './session'

export class ApiError extends Error {
  constructor(public status: number, public code: string, public fields: string[] = []) { super(code) }
}
const baseUrl = (import.meta.env.VITE_API_BASE_URL ?? '').replace(/\/$/, '')
const isRecord = (value: unknown): value is Record<string, unknown> => typeof value === 'object' && value !== null
export async function api<T>(path: string, options: { method?: string; body?: unknown; signal?: AbortSignal; anonymous?: boolean } = {}): Promise<T> {
  const session = options.anonymous ? null : currentSession()
  if (!options.anonymous && !session) throw new ApiError(401, 'unauthorized')
  const headers: Record<string, string> = { Accept: 'application/json' }
  if (options.body !== undefined) headers['Content-Type'] = 'application/json'
  if (session) headers.Authorization = `Bearer ${session.accessToken}`
  // Network errors propagate without clearing a valid session. Never log request/response data.
  const response = await fetch(baseUrl + path, { method: options.method ?? 'GET', headers,
    body: options.body === undefined ? undefined : JSON.stringify(options.body), signal: options.signal, credentials: 'omit' })
  if (response.status === 401 && session && currentSession() === session) clearSession(true)
  if (!response.ok) {
    const problem: unknown = await response.json().catch(() => null)
    const code = isRecord(problem) && typeof problem.code === 'string' ? problem.code : 'request_failed'
    const fields = isRecord(problem) && isRecord(problem.errors) ? Object.keys(problem.errors) : []
    throw new ApiError(response.status, code, fields)
  }
  if (session && currentSession() !== session) throw new DOMException('Session changed', 'AbortError')
  if (response.status === 204) return undefined as T
  return await response.json() as T
}
const errors: Record<string, string> = {
  rate_limited: 'Bạn thao tác quá nhanh. Vui lòng chờ một lúc rồi thử lại.',
  request_too_large: 'Yêu cầu vượt quá kích thước cho phép.',
  idempotency_conflict: 'Mã gửi này đã được dùng với nội dung khác. Không thể gửi lại nội dung này bằng cùng mã.',
  invalid_credentials: 'Tên đăng nhập hoặc mật khẩu không đúng.', username_taken: 'Tên đăng nhập này đã được sử dụng.',
  validation_failed: 'Thông tin chưa hợp lệ. Vui lòng kiểm tra các trường và thử lại.',
  unauthorized: 'Phiên đăng nhập đã hết hạn. Vui lòng đăng nhập lại.', membership_required: 'Bạn cần tham gia phòng trước khi xem nội dung.',
  room_not_found: 'Phòng không tồn tại hoặc bạn không còn quyền truy cập.', user_not_found: 'Không tìm thấy tên đăng nhập này.',
  owner_required: 'Chỉ chủ phòng mới được thêm thành viên.', owner_cannot_leave: 'Chủ phòng chưa thể rời phòng.',
  private_room_required: 'Chỉ có thể thêm thành viên vào phòng riêng tư.',
  subscription_cleanup_failed: 'Membership có thể đã xóa nhưng thu hồi kết nối chưa hoàn tất. Hãy thử rời phòng lại.',
  revocation_event_failed: 'Bạn đã rời phòng nhưng thông báo tới các tab khác chưa gửi được. Hãy thử lại.',
}
export function errorText(error: unknown) {
  if (error instanceof ApiError) return errors[error.code] ?? 'Không thể hoàn tất yêu cầu. Vui lòng thử lại.'
  return 'Không kết nối được máy chủ. Kiểm tra mạng và thử lại.'
}
export const isAborted = (error: unknown) => error instanceof DOMException && error.name === 'AbortError'
