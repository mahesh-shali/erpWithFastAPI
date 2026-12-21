import { expect, test } from '@playwright/test';

/** Profit & Loss and Balance Sheet with the GST demo organization. Reads only; compares the screens with each other instead of fixed figures. */
test('Profit and loss and balance sheet agree with each other, the bank and the ledger', async ({ page }) => {
  await page.goto('/login');
  await page.getByLabel('Email').fill('gst@demo.com');
  await page.getByLabel('Password').fill('Gst@12345');
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.locator('.user-chip .role')).toHaveText('SuperAdmin');
  await page.goto('/accounts/bank-accounts');
  const bank = /₹[\d,]+\.\d\d/.exec(await page.getByRole('row', { name: /HDFC Current/ }).innerText())![0];

  const menu = page.getByRole('navigation', { name: 'Main menu' });
  await menu.getByRole('button', { name: 'Financial Statements' }).click();
  await menu.getByRole('link', { name: 'Balance Sheet' }).click();
  const owed = page.getByRole('table', { name: 'Liabilities' }), owned = page.getByRole('table', { name: 'Assets' });
  await expect(owned.getByRole('row', { name: /^HDFC Current/ })).toContainText(bank);
  const last = async (row: ReturnType<typeof owed.getByRole>) => (await row.getByRole('cell').last().innerText()).trim();
  expect(await last(owed.getByRole('row', { name: /^Total liabilities/ }))).toBe(await last(owned.getByRole('row', { name: /^Total assets/ })));
  const profit = await last(owed.getByRole('row', { name: /^This financial year/ }));

  await owed.getByRole('link', { name: 'This financial year' }).click();
  const table = page.getByRole('table', { name: 'Profit and loss' });
  await expect(table.getByRole('row', { name: /^Net (profit|loss)/ })).toContainText(profit);
  await table.getByRole('link', { name: 'Sales', exact: true }).click();
  await expect(page.getByRole('table', { name: 'Entries' })).toContainText('SI-00002');
  await page.goBack();
  await expect(table).toBeVisible();
});
