import { useOutletContext } from 'react-router'
export function useRoomsChanged() { return useOutletContext<() => void>() }
