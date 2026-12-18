import { randomBytes } from 'node:crypto'
import { expect, test } from '@playwright/test'
import { setupToken } from '../stack.js'
import { totp } from '../totp.js'

const ROOT = { name: 'rootuser', password: `E2e-${randomBytes(12).toString('hex')}` }
const tour = (page, name) => page.locator(`[data-tour="${name}"]`)

/** One browser for the whole story, so that the tests after the first are signed in. */
let page

test.describe.configure({ mode: 'serial' })
test.beforeAll(async ({ browser }) => { page = await browser.newPage() })
test.afterAll(async () => { await page.close() })

async function signOut() {
  await tour(page, 'nav.account').click()
  await tour(page, 'account.sign-out').click()
  await expect(page.locator('#username')).toBeVisible()
}

async function signIn(user, password) {
  await page.locator('#username').fill(user)
  await page.locator('#password').fill(password)
  await page.locator('form button[type=submit]').click()
}

test('the first start asks for the setup token and a password', async () => {
  await page.goto('/')
  await page.locator('#setupToken').fill(setupToken())
  await page.locator('#setupPassword').fill(ROOT.password)
  await page.locator('#setupRepeat').fill(ROOT.password)
  await page.locator('form button[type=submit]').click()
  await page.locator('#setupTitle').fill('Browser tests')
  await page.locator('form button[type=submit]').click()
  await page.locator('.setup-container button.login-button').click()

  await expect(page).toHaveURL(/dashboard/)
  await expect(tour(page, 'nav.workflows')).toBeVisible()
})

test('a template becomes a workflow that runs', async () => {
  await tour(page, 'nav.workflows').click()
  await tour(page, 'workflows.templates').click()
  await page.getByRole('button', { name: /^Use template: Remember a value/ }).click()

  await expect(page).toHaveURL(/\/workflows\/[0-9a-f-]{36}\/builder/)
  await expect(page.locator('.react-flow__node')).toHaveCount(2)

  await tour(page, 'builder.test').click()
  await expect(page.locator('.wfb-test-banner.is-completed')).toBeVisible({ timeout: 45_000 })
})

test('an administrator adds a user, who can sign in', async () => {
  const password = `E2e-${randomBytes(12).toString('hex')}`

  await page.goto('/settings/users')
  await tour(page, 'users.new').click()
  await page.locator('#userName').fill('ada')
  await page.locator('#name').fill('Ada')
  await page.locator('#surname').fill('Lovelace')
  await page.locator('#password').fill(password)
  await page.locator('#confirmPassword').fill(password)
  await page.getByRole('checkbox', { name: 'SuperAdmin' }).check()
  await tour(page, 'users.save').click()
  await expect(page.getByText('Ada Lovelace')).toBeVisible()

  await page.goto('/dashboard')
  await signOut()
  await signIn('ada', password)
  await expect(tour(page, 'nav.account')).toBeVisible()
  await signOut()
})

test('two-step sign-in asks for a code', async () => {
  await signIn(ROOT.name, 'not the password')
  await expect(page.getByRole('alert')).toBeVisible()
  await signIn(ROOT.name, ROOT.password)
  await expect(tour(page, 'nav.account')).toBeVisible()

  await page.goto('/profile')
  await tour(page, 'profile.two-factor-on').click()
  await page.locator('#twoFactorPassword').fill(ROOT.password)
  await tour(page, 'profile.two-factor-submit').click()

  const secret = await page.locator('.two-factor-secret').textContent()

  // The code before the current one, so that the current one is still unused for the sign-in.
  await page.locator('#twoFactorCode').fill(totp(secret, -1))
  await tour(page, 'profile.two-factor-submit').click()
  await expect(page.locator('.two-factor-codes li')).toHaveCount(10)
  await expect(page.locator('[data-tour-state="two-factor-on"]')).toBeVisible()

  const recoveryCode = await page.locator('.two-factor-codes li').first().textContent()

  await signOut()
  await signIn(ROOT.name, ROOT.password)
  await page.locator('#code').fill('000000')
  await page.locator('form button[type=submit]').click()
  await expect(page.getByRole('alert')).toBeVisible()
  await page.locator('#code').fill(totp(secret))
  await page.locator('form button[type=submit]').click()
  await expect(tour(page, 'nav.account')).toBeVisible()

  await page.goto('/profile')
  await tour(page, 'profile.two-factor-off').click()
  await page.locator('#twoFactorPassword').fill(ROOT.password)
  await page.locator('#twoFactorCode').fill(recoveryCode)
  await tour(page, 'profile.two-factor-submit').click()
  await expect(page.locator('[data-tour-state="two-factor-off"]')).toBeVisible()
})
