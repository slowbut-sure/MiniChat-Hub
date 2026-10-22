import { useEffect, useId, useRef } from 'react'
import type { ReactNode } from 'react'
import { Button } from './ui'
import { Icon } from './Icon'

export function Modal({ title, children, onClose, drawer = false, side = 'right' }: { title: string; children: ReactNode; onClose: () => void; drawer?: boolean; side?: 'left' | 'right' }) {
  const ref = useRef<HTMLDialogElement>(null)
  const titleId = useId()
  useEffect(() => {
    const dialog = ref.current!
    const trigger = document.activeElement instanceof HTMLElement ? document.activeElement : null
    dialog.showModal()
    return () => { dialog.close(); if (trigger?.isConnected) trigger.focus({ preventScroll: true }) }
  }, [])
  return <dialog ref={ref} className={`modal${drawer ? ` drawer drawer-${side}` : ''}`} aria-labelledby={titleId} onCancel={event => { event.preventDefault(); onClose() }} onKeyDown={event => {
    if (event.key !== 'Tab') return
    const controls = [...event.currentTarget.querySelectorAll<HTMLElement>('a[href], button:not(:disabled), input:not(:disabled), select:not(:disabled), textarea:not(:disabled), [tabindex="0"]')].filter(element => element.getClientRects().length > 0)
    const first = controls[0]
    const last = controls.at(-1)
    if (event.shiftKey && document.activeElement === first) { event.preventDefault(); last?.focus() }
    else if (!event.shiftKey && document.activeElement === last) { event.preventDefault(); first?.focus() }
  }}>
    <header className="modal-heading"><h2 id={titleId}>{title}</h2><Button variant="ghost" aria-label={`Đóng ${title.toLowerCase()}`} onClick={onClose}><Icon name="close" /></Button></header>
    <div className="modal-body">{children}</div>
  </dialog>
}
