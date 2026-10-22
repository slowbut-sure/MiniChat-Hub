import { captureFailure } from './support'
import { test, expect } from '@playwright/test'

test('two authenticated contexts receive messages once, switch groups and revoke access', async ({ browser, request }, testInfo) => {
  test.setTimeout(120_000)
  const suffix = crypto.randomUUID().replaceAll('-', '').slice(0, 10)
  const password = `A9${crypto.randomUUID()}`
  const users = [`owner_${suffix}`, `member_${suffix}`]
  const contexts = await Promise.all(users.map(() => browser.newContext()))
  try {
    const pages = await Promise.all(contexts.map(context => context.newPage()))
    const sockets = [0, 0]
    const closed = [0, 0]
    for (const [index, page] of pages.entries()) {
      page.on('websocket', socket => { if (socket.url().includes('/hubs/chat')) { sockets[index]++; socket.on('close', () => { closed[index]++ }) } })
      expect((await request.post('/api/auth/register', { data: { username: users[index], password } })).status()).toBe(201)
      await page.goto('/login')
      await page.getByLabel('Tên đăng nhập').fill(users[index])
      await page.getByLabel('Mật khẩu', { exact: true }).fill(password)
      await page.getByRole('button', { name: 'Đăng nhập', exact: true }).click()
      await expect(page.getByLabel('Trạng thái kết nối')).toHaveText('Đã kết nối')
    }
    const [owner, member] = pages
    await owner.getByRole('link', { name: 'Tạo phòng mới', exact: true }).first().click()
    await owner.getByLabel('Tên phòng').fill(`Private ${suffix}`)
    await owner.getByLabel('Quyền truy cập').selectOption('private')
    await owner.getByRole('button', { name: 'Tạo phòng', exact: true }).click()
    await expect(owner.getByLabel('Tin nhắn', { exact: true })).toBeEnabled()
    const roomUrl = owner.url()
    await owner.getByRole('button', { name: 'Mời thành viên', exact: true }).click()
    await owner.getByLabel('Thêm bằng tên đăng nhập').fill(users[1])
    await owner.getByRole('button', { name: 'Thêm thành viên', exact: true }).click()
    await expect(owner.getByText('Đã thêm thành viên.')).toBeVisible()
    await member.getByRole('button', { name: 'Làm mới phòng của tôi' }).click()
    await member.getByRole('link', { name: `Private ${suffix}`, exact: true }).click()
    await expect(member.getByLabel('Tin nhắn', { exact: true })).toBeEnabled()
    // Observe subscription acknowledgement through an actual delivered probe.
    await owner.getByLabel('Tin nhắn', { exact: true }).fill('Realtime probe')
    await owner.getByRole('button', { name: 'Gửi tin' }).click()
    await expect(member.locator('.message-content').filter({ hasText: /^Realtime probe$/ })).toHaveCount(1)
    await expect(owner.locator('.message-content').filter({ hasText: /^Realtime probe$/ })).toHaveCount(1)
    await member.getByLabel('Tin nhắn', { exact: true }).fill('Realtime reply')
    await member.getByRole('button', { name: 'Gửi tin' }).click()
    await expect(owner.locator('.message-content').filter({ hasText: /^Realtime reply$/ })).toHaveCount(1)
    await expect(member.locator('.message-content').filter({ hasText: /^Realtime reply$/ })).toHaveCount(1)
    await owner.getByRole('link', { name: 'Tạo phòng mới', exact: true }).click()
    await owner.getByLabel('Tên phòng').fill(`Other ${suffix}`)
    await owner.getByRole('button', { name: 'Tạo phòng', exact: true }).click()
    await expect(owner.getByLabel('Tin nhắn', { exact: true })).toBeEnabled()
    await owner.getByLabel('Tin nhắn', { exact: true }).fill('Other room only')
    await owner.getByRole('button', { name: 'Gửi tin' }).click()
    await expect(owner.getByText('Đã lưu')).toHaveCount(1)
    await expect(member.locator('.message-content').filter({ hasText: /^Other room only$/ })).toHaveCount(0)
    await owner.getByRole('link', { name: `Private ${suffix}`, exact: true }).click()
    await expect(owner.getByLabel('Tin nhắn', { exact: true })).toBeEnabled()
    await member.getByLabel('Tin nhắn', { exact: true }).fill('Back in private')
    await member.getByRole('button', { name: 'Gửi tin' }).click()
    await expect(owner.locator('.message-content').filter({ hasText: /^Back in private$/ })).toHaveCount(1)
    expect(sockets).toEqual([1, 1]) // Vite dev renders StrictMode; no duplicate transports.

    // REST leave outside this page triggers revocation on its existing connection.
    const login = await request.post('/api/auth/login', { data: { username: users[1], password } })
    const auth = await login.json() as { accessToken: string }
    const roomId = roomUrl.split('/').at(-1)
    await contexts[0].setOffline(true)
    await expect(owner.getByLabel('Trạng thái kết nối')).not.toHaveText('Đã kết nối', { timeout: 45_000 })
    for (let index = 0; index < 55; index++) {
      const response = await request.post(`/api/rooms/${roomId}/messages`, {
        headers: { Authorization: `Bearer ${auth.accessToken}` },
        data: { content: `Offline message ${index}`, clientMessageId: crypto.randomUUID() },
      })
      expect(response.status()).toBe(201)
    }
    await contexts[0].setOffline(false)
    // Automatic retries may have exhausted while offline: manual retry uses the same manager.
    if (await owner.getByRole('button', { name: 'Kết nối lại', exact: true }).isVisible()) await owner.getByRole('button', { name: 'Kết nối lại', exact: true }).click()
    await expect(owner.getByLabel('Trạng thái kết nối')).toHaveText('Đã kết nối', { timeout: 45_000 })
    await expect(owner.locator('.message-content')).toHaveCount(58, { timeout: 15_000 })
    expect(sockets[0]).toBeGreaterThan(1)
    expect((await request.delete(`/api/rooms/${roomId}/membership`, { headers: { Authorization: `Bearer ${auth.accessToken}` } })).status()).toBe(204)
    await expect(member).toHaveURL(/\/chat$/)
    await expect(member.locator('.message-content')).toHaveCount(0)
    await expect(member.getByRole('navigation', { name: 'Phòng đã tham gia' }).getByText(`Private ${suffix}`)).toHaveCount(0)
    await owner.getByRole('button', { name: 'Đăng xuất' }).click()
    await member.getByRole('button', { name: 'Đăng xuất' }).click()
    await expect.poll(() => closed).toEqual(sockets)
    await expect(owner.locator('.message-content')).toHaveCount(0)
  } catch (error) { await captureFailure(contexts, testInfo); throw error }
  finally { await Promise.all(contexts.map(context => context.close())) }
})
