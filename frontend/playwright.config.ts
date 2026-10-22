import { defineConfig } from '@playwright/test'

export default defineConfig({
  metadata: { captureUiScreenshots: process.env.UI_SCREENSHOTS === '1' },
  testDir: './tests/browser',
  workers: 1,
  timeout: 60_000,
  retries: 0,
  reporter: [['list'], ['html', { open: 'never' }]],
  use: { baseURL: process.env.E2E_BASE_URL ?? 'http://localhost:5174', trace: 'retain-on-failure', screenshot: 'only-on-failure', video: 'off' },
  webServer: process.env.E2E_BASE_URL ? undefined
    : { command: 'npm run dev -- --port 5174', url: 'http://localhost:5174', reuseExistingServer: false },
})
