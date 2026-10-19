import type { BrowserContext, TestInfo } from '@playwright/test'

// Manually-created contexts close in finally; capture their pages before closing on failure.
export async function captureFailure(contexts: BrowserContext[], testInfo: TestInfo) {
  await Promise.allSettled(contexts.flatMap((context, index) => context.pages().map(async (page, pageIndex) => {
    if (page.isClosed()) return
    const path = testInfo.outputPath(`context-${index}-page-${pageIndex}.png`)
    await page.screenshot({ path, fullPage: true, timeout: 5000 })
    await testInfo.attach(`context-${index}-page-${pageIndex}`, { path, contentType: 'image/png' })
  })))
}
