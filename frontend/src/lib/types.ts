export interface Account { id: string; username: string }
export interface Session { accessToken: string; expiresAtUtc: string; user: Account }
export interface Room { id: string; name: string; description: string | null; visibility: 'public' | 'private'; ownerId: string; createdAtUtc: string; isMember: boolean }
export interface Member { userId: string; username: string; joinedAtUtc: string }
export interface Page<T> { items: T[]; nextCursor: string | null; hasMore: boolean }
export interface Message { id: string; roomId: string; sender: Account; content: string; createdAtUtc: string; clientMessageId: string; sequence: string }
export interface MessagePage { items: Message[]; hasMore: boolean; nextBeforeSequence: string | null; nextAfterSequence: string | null; highWatermarkSequence: string }
export interface Notification { id: string; roomId: string; messageId: string; type: 'mention'; createdAtUtc: string; readAtUtc: string | null; preview: string | null }
export interface NotificationRead { notificationId: string | null; readAtUtc: string }
