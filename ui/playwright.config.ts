import { defineConfig } from '@playwright/test'

// Browser tests of the real page against a running host. BASE_URL chooses which one: the Vite dev server
// by default, or a deployed page. They are not part of `npm test`, because they need a host to talk to.
export default defineConfig({
  testDir: 'e2e',
  timeout: 150_000,
  reporter: 'list',
  use: {
    baseURL: process.env.BASE_URL ?? 'http://localhost:5173',
    viewport: { width: 1440, height: 900 },
    screenshot: 'only-on-failure',
  },
})
