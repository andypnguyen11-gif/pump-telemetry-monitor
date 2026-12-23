import react from '@vitejs/plugin-react'
import { defineConfig } from 'vitest/config'

// The dashboard host (src/PumpTelemetry.Dashboard) serves the API. The dev server passes /api on to it,
// so the page and the API look like one origin to the browser.
export default defineConfig({
  plugins: [react()],
  build: {
    // The 3D view is one chunk, mostly Three.js, and is fetched after the rest of the page has drawn.
    chunkSizeWarningLimit: 700,
  },
  server: {
    proxy: {
      '/api': 'http://localhost:5180',
    },
  },
  test: {
    environment: 'node',
    // The browser tests in e2e/ are run by Playwright against a running host, not by Vitest.
    exclude: ['e2e/**', 'node_modules/**'],
  },
})
