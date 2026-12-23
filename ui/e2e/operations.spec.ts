import { expect, test, type Page } from '@playwright/test'

// These run against a live host with real pumps, so they wait for things to happen and check what must
// then be true. They never assume the host is fresh: a shared demo has had other visitors.

/** Fails the test at the end if the page logged an error while it ran. */
function watchForErrors(page: Page): string[] {
  const errors: string[] = []
  page.on('pageerror', (error) => errors.push(error.message))
  page.on('console', (message) => {
    if (message.type() === 'error') {
      errors.push(message.text())
    }
  })
  return errors
}

test('the page opens on the pipeline and the operations view is one click away', async ({ page }) => {
  const errors = watchForErrors(page)
  await page.goto('/')

  await expect(page.getByRole('heading', { name: 'Producers' })).toBeVisible()
  await expect(page.getByRole('link', { name: 'Pipeline' })).toHaveAttribute('aria-current', 'page')

  await page.getByRole('link', { name: 'Operations' }).click()

  await expect(page).toHaveURL(/#operations$/)
  await expect(page.getByRole('heading', { name: 'Alert scorecard' })).toBeVisible()
  await expect(page.getByRole('heading', { name: 'Headroom' })).toBeVisible()
  await expect(page.getByRole('heading', { name: 'Trends' })).toBeVisible()
  await expect(page.getByRole('heading', { name: 'Producers' })).toBeHidden()
  expect(errors).toEqual([])
})

test('a link to the operations view opens it, and Back returns to the pipeline', async ({ page }) => {
  await page.goto('/#operations')
  await expect(page.getByRole('heading', { name: 'Trends' })).toBeVisible()

  await page.getByRole('link', { name: 'Pipeline' }).click()
  await expect(page.getByRole('heading', { name: 'Producers' })).toBeVisible()

  await page.goBack()
  await expect(page.getByRole('heading', { name: 'Trends' })).toBeVisible()
})

test('every pump has four charts with a line, and a headroom row', async ({ page }) => {
  const errors = watchForErrors(page)
  await page.goto('/#operations')

  const pumps = page.locator('.trend-pump')
  await expect(pumps).toHaveCount(4)
  await expect(page.locator('.trend svg')).toHaveCount(16)

  // A line needs two points, so this waits for the stored history or for a few seconds of live readings.
  for (let index = 0; index < 4; index++) {
    await expect(pumps.nth(index).locator('.trend:has(.series-line)')).toHaveCount(4, { timeout: 30_000 })
  }

  await expect(page.locator('.headroom tbody tr')).toHaveCount(4)
  await expect(page.locator('.headroom tbody tr').first().locator('.headroom-value')).toHaveCount(4)
  await expect(page.locator('.scorecard .stat')).toHaveCount(5)
  expect(errors).toEqual([])
})

test('choosing a longer time span redraws the charts with bigger points', async ({ page }) => {
  await page.goto('/#operations')
  const controls = page.locator('.trend-controls')
  await expect(controls).toContainText('worst value of 2 s')

  await page.getByRole('button', { name: 'Last 30 min' }).click()

  await expect(page.getByRole('button', { name: 'Last 30 min' })).toHaveAttribute('aria-pressed', 'true')
  await expect(page.getByRole('button', { name: 'Last 5 min' })).toHaveAttribute('aria-pressed', 'false')
  await expect(controls).toContainText('worst value of 8 s')
  await expect(page.locator('.trend:has(.series-line)').first()).toBeVisible({ timeout: 30_000 })
})

test('pointing at a chart reads out the value and its time, and opens a tooltip', async ({ page }) => {
  await page.goto('/#operations')
  const chart = page.locator('.trend').first()
  await expect(chart.locator('.series-line').first()).toBeVisible({ timeout: 30_000 })
  await expect(chart.locator('.trend-readout')).toContainText('now')

  await chart.locator('.trend-hit').hover()

  await expect(chart.locator('.trend-readout')).toContainText(/at \d\d:\d\d:\d\d/)
  await expect(chart.locator('.hover-dot')).toBeVisible()

  // The first chart is a pressure chart, and the tooltip says where the value stands against its limit.
  const tooltip = chart.locator('.trend-tooltip')
  await expect(tooltip).toContainText(/\d\d:\d\d:\d\d/)
  await expect(tooltip).toContainText('psi')
  await expect(tooltip).toContainText(/(\d+% below|past) critical \d+/)

  await page.mouse.move(0, 0)
  await expect(tooltip).toBeHidden()
})

test('a bearing fault is warned of, alerted on, marked on the chart, and counted in the scorecard', async ({ page, request }) => {
  const before = await (await request.get('/api/insights')).json()
  await page.goto('/#operations')

  // The last pump, to stay out of the way of the other tests, which read the first.
  const pump = page.locator('.trend-pump').last()
  const vibration = pump.locator('.trend', { hasText: 'Vibration' })
  await expect(vibration.locator('.series-line').first()).toBeVisible({ timeout: 30_000 })
  await pump.getByRole('button', { name: 'Bearing wear' }).click()

  // The critical vibration alert is marked on the vibration chart once the fault has run its course.
  await expect(vibration.locator('.alert-mark-critical').first()).toBeAttached({ timeout: 120_000 })
  await expect(vibration.locator('.alert-mark-warning').first()).toBeAttached()

  // The scorecard asks the host every few seconds, so give it a moment to catch up with the alert.
  await expect
    .poll(async () => {
      const now = await (await request.get('/api/insights')).json()
      return now.trendHits + now.trendMisses + now.trendPending
    }, { timeout: 15_000 })
    .toBeGreaterThan(before.trendHits + before.trendMisses + before.trendPending)
  await expect(page.locator('.scorecard .stat').first().locator('.figure')).toContainText(/\d+ of \d+/, { timeout: 45_000 })
})
