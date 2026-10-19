import { createContext, useContext } from 'react'
import type { ChatConnection } from './realtime'

export const RealtimeContext = createContext<Pick<ChatConnection, 'onMessage' | 'room' | 'onTyping' | 'setTyping' | 'onPresenceSnapshot' | 'onPresenceChanged'> | null>(null)
export function useRealtime() { return useContext(RealtimeContext) }
