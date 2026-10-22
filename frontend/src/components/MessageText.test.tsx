import { render } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import { MessageText } from './MessageText'

describe('MessageText', () => {
  it('highlights complete mentions while preserving text and username boundaries', () => {
    const content = 'Hi @Alice_01, (@bob)! email@alice.com @ab @abcdefghijklmnopqrstuvwxyz1234567extra'
    const { container } = render(<p><MessageText content={content} /></p>)
    expect(container.textContent).toBe(content)
    expect([...container.querySelectorAll('mark')].map(mark => mark.textContent)).toEqual(['@Alice_01', '@bob'])
  })

  it('keeps HTML and line breaks as literal text', () => {
    const content = '<img src=x onerror=alert(1)>\n@alice <script>alert(1)</script>'
    const { container } = render(<p><MessageText content={content} /></p>)
    expect(container.textContent).toBe(content)
    expect(container.querySelector('img, script')).toBeNull()
    expect(container.querySelector('mark')).toHaveTextContent('@alice')
  })
})
