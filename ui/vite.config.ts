import react from '@vitejs/plugin-react'
import { defineConfig } from 'vitest/config'

// The dashboard host (src/PumpTelemetry.Dashboard) serves the API. The dev server passes /api on to it,
// so the page and the API look like one origin to the browser.
export default defineConfig({
  plugins: [react()],
  server: {
    proxy: {
      '/api': 'http://localhost:5180',
    },
  },
  test: {
    environment: 'node',
  },
})
