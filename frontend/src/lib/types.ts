export interface Account { id: string; username: string }
export interface Session { accessToken: string; expiresAtUtc: string; user: Account }
export interface Room { id: string; name: string; description: string | null; visibility: 'public' | 'private'; ownerId: string; createdAtUtc: string; isMember: boolean }
export interface Member { userId: string; username: string; joinedAtUtc: string }
export interface Page<T> { items: T[]; nextCursor: string | null; hasMore: boolean }
