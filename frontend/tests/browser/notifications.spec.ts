import { captureFailure } from './support'
import { test, expect } from '@playwright/test'

test('notification badge, old-message navigation and read synchronization across two contexts', async ({ browser, request }, testInfo) => {
  test.setTimeout(120_000)
  const suffix = crypto.randomUUID().replaceAll('-', '').slice(0, 10)
  const password = `Az9_${crypto.randomUUID()}`
  const owner = `owner_${suffix}`, member = `member_${suffix}`
  for (const username of [owner, member]) expect((await request.post('/api/auth/register', { data: { username, password } })).status()).toBe(201)
  const login = await request.post('/api/auth/login', { data: { username: owner, password } })
  const auth = await login.json() as { accessToken: string }
  const headers = { Authorization: `Bearer ${auth.accessToken}` }
  const roomResponse = await request.post('/api/rooms', { headers, data: { name: 'Notification test', visibility: 'private' } })
  const room = await roomResponse.json() as { id: string }
  expect((await request.post(`/api/rooms/${room.id}/members`, { headers, data: { username: member } })).status()).toBe(204)
  async function send(content: string) {
    const response = await request.post(`/api/rooms/${room.id}/messages`, { headers, data: { content, clientMessageId: crypto.randomUUID() } })
    expect(response.status()).toBe(201)
    return response.json() as Promise<{ id: string }>
  }
  const contexts = await Promise.all([browser.newContext(), browser.newContext()])
  try {
    const pages = await Promise.all(contexts.map(context => context.newPage()))
    for (const page of pages) {
      await page.goto('/login'); await page.getByLabel('Tên đăng nhập').fill(member); await page.getByLabel('Mật khẩu', { exact: true }).fill(password)
      await page.getByRole('button', { name: 'Đăng nhập', exact: true }).click()
      await expect(page.getByLabel('Trạng thái kết nối')).toHaveText('Đã kết nối')
      await expect(page.getByLabel('Số thông báo chưa đọc')).toHaveText('0')
      await page.getByRole('button', { name: 'Thông báo', exact: true }).click()
    }
    await send(`@${member} first`)
    for (const page of pages) await expect(page.getByLabel('Số thông báo chưa đọc')).toHaveText('1')
    await pages[0].getByRole('button', { name: 'Đánh dấu đã đọc', exact: true }).click()
    for (const page of pages) { await expect(page.getByLabel('Số thông báo chưa đọc')).toHaveText('0'); await expect(page.getByText('Đã đọc', { exact: true })).toHaveCount(1) }
    await send(`@${member} second`)
    await expect(pages[0].getByLabel('Số thông báo chưa đọc')).toHaveText('1')
    await pages[0].getByRole('button', { name: 'Đọc tất cả', exact: true }).click()
    for (const page of pages) await expect(page.getByLabel('Số thông báo chưa đọc')).toHaveText('0')
    await contexts[0].setOffline(true)
    await expect(pages[0].getByLabel('Trạng thái kết nối')).not.toHaveText('Đã kết nối', { timeout: 45_000 })
    await send(`@${member} missed while offline`)
    await expect(pages[1].getByLabel('Số thông báo chưa đọc')).toHaveText('1')
    await pages[1].getByRole('button', { name: 'Đọc tất cả', exact: true }).click()
    await expect(pages[1].getByLabel('Số thông báo chưa đọc')).toHaveText('0')
    await contexts[0].setOffline(false)
    if (await pages[0].getByRole('button', { name: 'Kết nối lại', exact: true }).isVisible()) await pages[0].getByRole('button', { name: 'Kết nối lại', exact: true }).click()
    await expect(pages[0].getByLabel('Trạng thái kết nối')).toHaveText('Đã kết nối', { timeout: 45_000 })
    await expect(pages[0].getByLabel('Số thông báo chưa đọc')).toHaveText('0')
    await expect(pages[0].getByText('Đã đọc', { exact: true })).toHaveCount(3)
    const target = await send(`@${member} target`)
    for (let index = 0; index < 51; index++) await send(`History filler ${index}`)
    await expect(pages[0].getByLabel('Số thông báo chưa đọc')).toHaveText('1')
    await pages[0].getByRole('button', { name: /Bạn được nhắc trong phòng/ }).first().click()
    await expect(pages[0]).toHaveURL(new RegExp(`messageId=${target.id}`))
    await expect(pages[0].locator('.message-target')).toHaveAttribute('data-message-key', target.id)
    await expect(pages[1].getByLabel('Số thông báo chưa đọc')).toHaveText('0')
    const memberLogin = await request.post('/api/auth/login', { data: { username: member, password } })
    const memberAuth = await memberLogin.json() as { accessToken: string }
    expect((await request.delete(`/api/rooms/${room.id}/membership`, { headers: { Authorization: `Bearer ${memberAuth.accessToken}` } })).status()).toBe(204)
    await expect(pages[0]).toHaveURL(/\/chat$/)
    await pages[1].getByRole('button', { name: /Bạn được nhắc trong phòng/ }).first().click()
    await expect(pages[1].getByRole('alert')).toContainText('không còn quyền')
    await expect(pages[1].getByText(`@${member} target`, { exact: true })).toHaveCount(0)
  } catch (error) { await captureFailure(contexts, testInfo); throw error }
  finally { await Promise.all(contexts.map(context => context.close())) }
})
