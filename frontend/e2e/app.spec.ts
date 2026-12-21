import { expect, test } from '@playwright/test';

async function login(page: import('@playwright/test').Page) {
  await page.goto('/login');
  await page.getByLabel('Email').fill('admin@demo.com');
  await page.getByLabel('Password').fill('Admin@123');
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.locator('.user-chip .role')).toHaveText('SuperAdmin'); // name is hidden on phones
}

test('unauthenticated user is redirected to login', async ({ page }) => {
  await page.goto('/');
  await expect(page).toHaveURL(/\/login$/);
});

test('dashboard shows seeded stats', async ({ page }) => {
  await login(page);
  // Exact label: the Sales analytics section below also has a "New customers" tile.
  const customers = page.locator('.stat').filter({ has: page.getByText('Customers', { exact: true }) });
  await expect(customers).toContainText('200');
});

// Needs a real GROQ_API_KEY in the stack; skipped otherwise.
test('chatbot answers a natural-language question from the database', async ({ page }) => {
  test.skip(!process.env.E2E_WITH_LLM, 'set E2E_WITH_LLM=1 to run against the live Groq API');
  await login(page);
  await page.getByRole('link', { name: 'AI Assistant' }).click();
  await page.getByLabel('question').fill('How many customers do I have?');
  await page.getByRole('button', { name: 'Ask' }).click();
  const reply = page.getByTestId('msg-assistant').last();
  await expect(reply).toContainText('200', { timeout: 45_000 });
  await expect(reply.getByText('SQL')).toBeVisible();
});

test('AI assistant answers with the local model', async ({ page }) => {
  test.skip(!process.env.E2E_WITH_LOCAL_LLM, 'set E2E_WITH_LOCAL_LLM=1 with LOCAL_LLM_BASE_URL set and Ollama running');
  test.setTimeout(330_000);
  await login(page);
  await page.getByRole('link', { name: 'AI Assistant' }).click();
  await page.getByLabel('AI model').selectOption('local');
  await page.getByLabel('question').fill('How many customers do I have?');
  await page.getByRole('button', { name: 'Ask' }).click();
  const reply = page.getByTestId('msg-assistant').last();
  await expect(reply).toContainText('(Local model)', { timeout: 300_000 });
});

test('SuperAdmin sees the Master menu and can open user rights', async ({ page }) => {
  await login(page);
  const nav = page.getByRole('navigation', { name: 'Main menu' });
  await nav.getByRole('button', { name: 'Master' }).click();
  await nav.getByRole('button', { name: 'Users' }).click();
  await nav.getByRole('link', { name: 'Users', exact: true }).click();
  await expect(page.getByRole('table', { name: 'Users' })).toContainText('admin@demo.com');
  await nav.getByRole('link', { name: 'User Rights' }).click();
  await expect(page.getByRole('heading', { name: 'User rights' })).toBeVisible();
});

test.describe('mobile', () => {
  test.use({ viewport: { width: 390, height: 844 } });

  test('side menu lives behind the hamburger button', async ({ page }) => {
    await login(page);
    const nav = page.getByRole('navigation', { name: 'Main menu' });
    await expect(nav).not.toBeInViewport();
    await page.getByRole('button', { name: 'Open menu' }).click();
    await expect(nav).toBeInViewport();
    await nav.getByRole('button', { name: 'Inventory' }).click();
    await nav.getByRole('button', { name: 'Stock Position' }).click();
    await nav.getByRole('link', { name: /Stock Position/ }).click();
    await expect(page.getByRole('heading', { name: 'Stock position' })).toBeVisible();
    await expect(nav).not.toBeInViewport(); // drawer closes after navigating

    // A page without a screen yet shows Coming soon
    await page.getByRole('button', { name: 'Open menu' }).click();
    await nav.getByRole('button', { name: 'Production' }).click();
    await nav.getByRole('button', { name: 'Shop Floor' }).click();
    await nav.getByRole('link', { name: /Job Cards/ }).click();
    await expect(page.getByRole('heading', { name: 'Coming soon' })).toBeVisible();
    await expect(nav).not.toBeInViewport(); // drawer closes after navigating
  });
});

test("the browser holds no token, and a SuperAdmin's session cookie pasted into another browser gives no access", async ({ browser }) => {
  const adminContext = await browser.newContext();
  const admin = await adminContext.newPage();
  await login(admin);
  // Nothing a page script (or a look at Local Storage) could copy:
  expect(await admin.evaluate(() => JSON.stringify(localStorage) + JSON.stringify(sessionStorage) + document.cookie)).not.toContain('eyJ');
  const stolen = (await adminContext.cookies()).find((c) => c.name === 'erp_session')!;
  expect(stolen.httpOnly).toBe(true);

  const staffContext = await browser.newContext(); // the other computer
  const staff = await staffContext.newPage();
  await staff.goto('/login');
  await staff.getByLabel('Email').fill('staff@demo.com');
  await staff.getByLabel('Password').fill('Staff@1234');
  await staff.getByRole('button', { name: 'Sign in' }).click();
  await expect(staff.locator('.user-chip .role')).toHaveText('User');

  await staffContext.addCookies([stolen]);
  expect(await staff.evaluate(async () => (await fetch('/api/users')).status)).toBe(401);

  // The app renews its own session: still the staff user, and the admin isn't disturbed.
  await staff.reload();
  await expect(staff.locator('.user-chip .role')).toHaveText('User');
  await expect.poll(() => staff.evaluate(async () => { // polled: the chip shows before the renewal has finished
    const res = await fetch('/api/auth/me');
    return res.ok ? (await res.json()).role : res.status;
  })).toBe('User');
  await admin.reload();
  await expect(admin.locator('.user-chip .role')).toHaveText('SuperAdmin');
});

test('an administrator ends a user\'s session and that browser is back at the login page', async ({ page, browser }) => {
  const staff = await (await browser.newContext()).newPage();
  await staff.goto('/login');
  await staff.getByLabel('Email').fill('staff@demo.com');
  await staff.getByLabel('Password').fill('Staff@1234');
  await staff.getByRole('button', { name: 'Sign in' }).click();
  await expect(staff.locator('.user-chip .role')).toHaveText('User');

  await login(page);
  await page.goto('/master/sessions');
  await page.getByLabel('Search').fill('staff@demo.com');
  const rows = page.getByRole('table', { name: 'Active sessions' }).locator('tbody tr');
  await expect(rows.filter({ hasText: 'admin@demo.com' })).toHaveCount(0);
  page.on('dialog', (d) => d.accept());
  await rows.first().getByRole('button', { name: 'Sign out', exact: true }).click(); // latest first
  await expect(page.getByRole('status')).toContainText('was signed out on that device');

  await staff.reload();
  await expect(staff).toHaveURL(/\/login$/);
});

test('two open tabs both stay signed in when the session is renewed at the same moment', async ({ context }) => {
  const a = await context.newPage();
  await login(a);
  const b = await context.newPage();
  await b.goto('/');
  await expect(b.locator('.user-chip .role')).toHaveText('SuperAdmin');

  await context.clearCookies({ name: 'erp_session' }); // as if it had expired
  await Promise.all([a.reload(), b.reload()]);
  for (const tab of [a, b]) await expect(tab.locator('.user-chip .role')).toHaveText('SuperAdmin');
  await a.goto('/master/customers');
  await expect(a.locator('.user-chip .role')).toHaveText('SuperAdmin');
});
