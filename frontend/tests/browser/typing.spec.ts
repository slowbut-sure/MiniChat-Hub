import { captureFailure } from './support'
import { test, expect } from '@playwright/test'

test('room presence and typing use real SignalR and clean up on disconnect', async ({ browser, request }, testInfo) => {
  const suffix = crypto.randomUUID().replaceAll('-', '').slice(0, 10)
  const names = [`typing_a_${suffix}`, `typing_b_${suffix}`]
  const password = `Az9_${crypto.randomUUID()}`
  for (const username of names) expect((await request.post('/api/auth/register', { data: { username, password } })).status()).toBe(201)
  const response = await request.post('/api/auth/login', { data: { username: names[0], password } })
  const auth = await response.json() as { accessToken: string }
  const headers = { Authorization: `Bearer ${auth.accessToken}` }
  const created = await request.post('/api/rooms', { headers, data: { name: 'Typing test', visibility: 'private' } })
  const room = await created.json() as { id: string }
  expect((await request.post(`/api/rooms/${room.id}/members`, { headers, data: { username: names[1] } })).status()).toBe(204)
  const contexts = await Promise.all([browser.newContext(), browser.newContext()])
  try {
    const pages = await Promise.all(contexts.map(context => context.newPage()))
    for (const [index, page] of pages.entries()) {
      await page.goto('/login')
      await page.getByLabel('Tên đăng nhập').fill(names[index])
      await page.getByLabel('Mật khẩu', { exact: true }).fill(password)
      await page.getByRole('button', { name: 'Đăng nhập', exact: true }).click()
      await expect(page.getByLabel('Trạng thái kết nối')).toHaveText('Đã kết nối')
      await page.getByRole('link', { name: 'Typing test', exact: true }).click()
      await expect(page.getByLabel('Tin nhắn', { exact: true })).toBeEnabled()
    }
    for (const page of pages) {
      await expect(page.getByLabel('Presence trong phòng')).toContainText('(2)')
      for (const name of names) await expect(page.getByLabel('Presence trong phòng')).toContainText(name)
    }
    await pages[0].getByLabel('Tin nhắn', { exact: true }).fill('draft')
    await expect(pages[1].locator('.typing-indicator')).toContainText(names[0])
    await expect(pages[0].locator('.typing-indicator')).toBeEmpty()
    await expect(pages[1].locator('.typing-indicator')).toBeEmpty({ timeout: 7000 })
    await pages[0].getByLabel('Tin nhắn', { exact: true }).fill('message')
    await expect(pages[1].locator('.typing-indicator')).toContainText(names[0])
    await pages[0].getByRole('button', { name: 'Gửi tin', exact: true }).click()
    await expect(pages[1].getByText('message', { exact: true })).toBeVisible()
    await expect(pages[1].locator('.typing-indicator')).toBeEmpty()
    await pages[0].close()
    await expect(pages[1].getByLabel('Presence trong phòng')).toContainText('(1)')
    await expect(pages[1].getByLabel('Presence trong phòng')).not.toContainText(names[0])
  } catch (error) { await captureFailure(contexts, testInfo); throw error }
  finally { await Promise.all(contexts.map(context => context.close())) }
})
