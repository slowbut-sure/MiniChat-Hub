import { render, screen } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import App from './App'

describe('Startup page', () => {
  it('identifies the app and makes its current availability clear', () => {
    render(<App />)

    expect(screen.getByRole('heading', { level: 1, name: 'MiniChat Hub' })).toBeInTheDocument()
    expect(screen.getByText(/Dự án đang trong giai đoạn khởi tạo/)).toBeVisible()
  })
})
