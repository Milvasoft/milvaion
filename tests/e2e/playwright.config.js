import { defineConfig, devices } from '@playwright/test'
import { URL } from './stack.js'

// One story from the first start on: every test needs what the ones before it did, so they run in order on one stack.
export default defineConfig({
  testDir: './specs',
  workers: 1,
  fullyParallel: false,
  maxFailures: 1,
  forbidOnly: !!process.env.CI,
  timeout: 60_000,
  expect: { timeout: 15_000 },
  reporter: process.env.CI ? [['github'], ['html', { open: 'never' }]] : 'list',
  globalSetup: './setup.js',
  globalTeardown: './teardown.js',
  use: { baseURL: URL, locale: 'en-US', trace: 'retain-on-failure', screenshot: 'only-on-failure', ...devices['Desktop Chrome'], viewport: { width: 1440, height: 900 }, channel: process.env.E2E_CHANNEL },
})
