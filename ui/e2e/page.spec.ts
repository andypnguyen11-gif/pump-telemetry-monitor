import { expect, test } from '@playwright/test'

// What the bar at the top and the explanations do on either view. Like the other browser tests these run
// against a live host that may have had other visitors, so they check what must be true and assume no more.

test('the bar at the top says whether the pipeline is running and what is active, on both views', async ({ page }) => {
  await page.goto('/')

  const bar = page.locator('.app-bar')
  const running = bar.locator('.pill').first()
  await expect(running).toHaveText(/Live|Paused|Stopped/)
  await expect(bar.getByRole('button', { name: /Active alerts: (All clear|\d+ (critical|warning))/ })).toBeVisible()

  await page.getByRole('link', { name: 'Operations' }).click()

  await expect(running).toHaveText(/Live|Paused|Stopped/)
  await expect(bar.getByRole('button', { name: /Active alerts:/ })).toBeVisible()
})

test('the alert summary opens the pipeline view and brings the active alerts into sight', async ({ page }) => {
  await page.goto('/#operations')
  await expect(page.getByRole('heading', { name: 'Trends' })).toBeVisible()

  await page.getByRole('button', { name: /Active alerts:/ }).click()

  await expect(page).toHaveURL(/#pipeline$/)
  await expect(page.getByRole('heading', { name: 'Active alerts' })).toBeInViewport()
})

test('an explanation takes the keyboard when it opens, and Escape closes it and hands the keyboard back', async ({ page }) => {
  await page.goto('/')
  const opener = page.getByRole('button', { name: 'Explain Channel' })

  await opener.click()

  const panel = page.getByRole('complementary', { name: 'About: Bounded channel' })
  await expect(panel).toBeVisible()
  await expect(panel.getByRole('button', { name: 'Close' })).toBeFocused()

  await page.keyboard.press('Escape')

  await expect(panel).toBeHidden()
  await expect(opener).toBeFocused()
})

test('every pump card says how the pump is doing in words', async ({ page }) => {
  await page.goto('/')

  // The four pumps and the watchdog share a class, so the watchdog is left out by its own.
  const cards = page.locator('.pump-card:not(.tick-card)')
  await expect(cards).toHaveCount(4)
  for (let index = 0; index < 4; index++) {
    await expect(cards.nth(index).locator('.state')).toHaveText(/Normal|Warning|Critical/, { timeout: 30_000 })
  }
})
