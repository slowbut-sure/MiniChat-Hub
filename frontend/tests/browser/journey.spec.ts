import { test, expect } from '@playwright/test'
import { captureFailure } from './support'

test('two users register, join, mention, catch up after reconnect and lose room access on leave', async ({ browser, request }, testInfo) => {
  test.setTimeout(150_000)
  const suffix = crypto.randomUUID().replaceAll('-', '').slice(0, 12)
  const users = [`journey_a_${suffix}`, `journey_b_${suffix}`]
  const password = `Az9_${crypto.randomUUID()}`
  const contexts = await Promise.all(users.map(() => browser.newContext()))
  try {
    const pages = await Promise.all(contexts.map(context => context.newPage()))
    for (const [index, page] of pages.entries()) {
      await page.goto('/register')
      await page.getByLabel('Tên đăng nhập').fill(users[index])
      await page.getByLabel('Mật khẩu', { exact: true }).fill(password)
      await page.getByRole('button', { name: 'Tạo tài khoản', exact: true }).click()
      await expect(page).toHaveURL(/\/login\?registered=1$/)
      await page.getByLabel('Tên đăng nhập').fill(users[index])
      await page.getByLabel('Mật khẩu', { exact: true }).fill(password)
      await page.getByRole('button', { name: 'Đăng nhập', exact: true }).click()
      await expect(page.getByLabel('Trạng thái kết nối')).toHaveText('Đã kết nối')
    }
    const [a, b] = pages
    const roomName = `Journey ${suffix}`
    await a.getByRole('link', { name: 'Tạo phòng mới', exact: true }).first().click()
    await a.getByLabel('Tên phòng').fill(roomName)
    await a.getByRole('button', { name: 'Tạo phòng', exact: true }).click()
    await expect(a.getByLabel('Tin nhắn', { exact: true })).toBeEnabled()
    const roomId = a.url().split('/').at(-1)
    await b.getByRole('link', { name: /Khám phá phòng/ }).first().click()
    await b.getByRole('article').filter({ has: b.getByRole('heading', { name: roomName, exact: true }) }).getByRole('button', { name: 'Tham gia phòng' }).click()
    await expect(b.getByLabel('Tin nhắn', { exact: true })).toBeEnabled()
    await expect(a.getByLabel('Presence trong phòng')).toContainText('(2)')
    let reloads = 0
    b.on('load', () => { reloads++ })
    const mention = `Hello @${users[1]}`
    await a.getByLabel('Tin nhắn', { exact: true }).fill(mention)
    await a.getByRole('button', { name: 'Gửi tin', exact: true }).click()
    await expect(b.locator('.message-content')).toHaveText([mention])
    await expect(b.getByLabel('Số thông báo chưa đọc')).toHaveText('1')
    await contexts[1].setOffline(true)
    await expect(b.getByLabel('Trạng thái kết nối')).not.toHaveText('Đã kết nối', { timeout: 45_000 })
    // Send through A's composer; 52 missed messages require multiple afterSequence pages.
    for (let index = 0; index < 52; index++) {
      await a.getByLabel('Tin nhắn', { exact: true }).fill(`Missed ${index}`)
      await a.getByRole('button', { name: 'Gửi tin', exact: true }).click()
      await expect(a.getByText('Đã lưu', { exact: true })).toHaveCount(index + 2)
    }
    await contexts[1].setOffline(false)
    if (await b.getByRole('button', { name: 'Kết nối lại', exact: true }).isVisible()) await b.getByRole('button', { name: 'Kết nối lại', exact: true }).click()
    await expect(b.getByLabel('Trạng thái kết nối')).toHaveText('Đã kết nối', { timeout: 45_000 })
    await expect(b.locator('.message-content')).toHaveText([mention, ...Array.from({ length: 52 }, (_, i) => `Missed ${i}`)], { timeout: 15_000 })
    expect(reloads).toBe(0)
    await b.getByRole('button', { name: 'Rời phòng', exact: true }).click()
    await b.getByRole('button', { name: 'Xác nhận rời phòng', exact: true }).click()
    await expect(b).toHaveURL(/\/chat$/)
    await expect(a.getByLabel('Presence trong phòng')).toContainText('(1)')
    const login = await request.post('/api/auth/login', { data: { username: users[1], password } })
    expect(login.ok()).toBe(true)
    const auth = await login.json() as { accessToken: string }
    const headers = { Authorization: `Bearer ${auth.accessToken}` }
    expect((await request.get(`/api/rooms/${roomId}/messages`, { headers })).status()).toBe(403)
    expect((await request.post(`/api/rooms/${roomId}/messages`, { headers, data: { content: 'denied', clientMessageId: crypto.randomUUID() } })).status()).toBe(403)
    await expect(b.locator('.message-content')).toHaveCount(0)
  } catch (error) { await captureFailure(contexts, testInfo); throw error }
  finally { await Promise.all(contexts.map(context => context.close())) }
})
