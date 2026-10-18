import { useCallback, useEffect, useRef, useState } from 'react'
import { api, errorText, isAborted } from './api'
import type { Page } from './types'

export function usePage<T>(path: string) {
  const [items, setItems] = useState<T[]>([])
  const [cursor, setCursor] = useState<string | null>(null)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState('')
  const pending = useRef(false)
  const controller = useRef<AbortController | null>(null)
  const load = useCallback(async (next: string | null = null) => {
    if (pending.current) return
    pending.current = true
    const request = new AbortController()
    controller.current = request
    setLoading(true); setError('')
    try {
      const page = await api<Page<T>>(path + '?limit=20' + (next ? `&cursor=${encodeURIComponent(next)}` : ''), { signal: request.signal })
      if (request.signal.aborted) return
      setItems(old => next ? [...old, ...page.items] : page.items)
      setCursor(page.nextCursor)
    } catch (failure) { if (!isAborted(failure) && !request.signal.aborted) setError(errorText(failure)) }
    finally { if (controller.current === request) { pending.current = false; if (!request.signal.aborted) setLoading(false) } }
  }, [path])
  useEffect(() => {
    // Start asynchronously so setup/cleanup in StrictMode cannot leave stale requests active.
    let active = true
    void Promise.resolve().then(() => { if (active) void load() })
    return () => { active = false; controller.current?.abort(); pending.current = false }
  }, [load])
  return { items, loading, error, cursor, refresh: () => load(), retry: () => load(items.length ? cursor : null), more: () => load(cursor) }
}
