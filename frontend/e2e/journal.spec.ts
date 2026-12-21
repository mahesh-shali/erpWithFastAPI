import { expect, test } from '@playwright/test';

/** Journal voucher → ledger → cancelled. In an organization of its own, so the demo companies keep their figures. No plan needed. */
test('Journal voucher: a new ledger, both sides equal, in the trial balance until cancelled', async ({ page }) => {
  const stamp = Date.now();
  await page.goto('/login');
  const res = await page.request.post('/api/auth/register', {
    data: { organizationName: `E2E Journal ${stamp}`, email: `journal${stamp}@e2e.test`, password: 'Passw0rd!', fullName: 'Owner' }, headers: { 'X-ERP-Client': 'web' },
  });
  expect(res.ok()).toBeTruthy();
  await page.evaluate((u) => localStorage.setItem('erp.user', JSON.stringify(u)), (await res.json()).user);
  await page.goto('/');
  const menu = page.getByRole('navigation', { name: 'Main menu' });
  await menu.getByRole('button', { name: 'Accounts' }).click();
  await menu.getByRole('button', { name: 'Vouchers' }).click();
  await menu.getByRole('link', { name: 'Journal Vouchers' }).click();
  await page.getByRole('link', { name: 'New journal voucher' }).click();

  for (const [name, group] of [['Machinery', 'Fixed Assets'], ['Share capital', 'Capital Account']]) {
    await page.getByRole('button', { name: 'New ledger' }).click();
    const form = page.getByRole('form', { name: 'Ledger', exact: true });
    await form.getByLabel('Ledger name').fill(name);
    await form.getByRole('combobox', { name: 'Group' }).selectOption(group);
    await form.getByRole('button', { name: 'Save ledger' }).click();
    await expect(form).toBeHidden();
  }
  await expect(page.getByLabel('Ledger 1')).toHaveValue('Machinery');
  await expect(page.getByLabel('Ledger 2')).toHaveValue('Share capital');
  await page.getByLabel('Narration').fill('Machine brought in by the owner');
  await page.getByLabel('Debit 1').fill('50000');
  await expect(page.getByRole('button', { name: 'Book voucher' })).toBeDisabled();
  await page.getByLabel('Credit 2').fill('50000');
  await page.getByRole('button', { name: 'Book voucher' }).click();
  await expect(page.getByRole('heading', { name: /JV\/001/ })).toBeVisible();

  await page.getByRole('link', { name: 'Machinery' }).click();
  await expect(page.getByRole('table', { name: 'Entries' })).toContainText('Share capital');
  await expect(page.getByRole('table', { name: 'Entries' })).toContainText('₹50,000.00 Dr');
  await page.getByRole('link', { name: /JV\/001/ }).click();
  page.on('dialog', (d) => void d.accept());
  await page.getByRole('button', { name: 'Cancel voucher' }).click();
  await expect(page.getByRole('status')).toContainText('Cancelled.');
  await page.goto('/accounts/ledger');
  await expect(page.getByText(/Nothing is booked yet/)).toBeVisible();
});
