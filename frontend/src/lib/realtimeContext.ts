import { createContext, useContext } from 'react'
import type { ChatConnection } from './realtime'

export const RealtimeContext = createContext<Pick<ChatConnection, 'onMessage' | 'room'> | null>(null)
export function useRealtime() { return useContext(RealtimeContext) }
