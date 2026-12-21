import { expect, test } from '@playwright/test';
import { readFileSync } from 'node:fs';

/** General Ledger with the GST demo organization of the dev seed. Reads only; compares with the bank screen instead of fixed figures. */
test('General ledger: trial balance, one ledger, its document, and the CSV', async ({ page }) => {
  await page.goto('/login');
  await page.getByLabel('Email').fill('gst@demo.com');
  await page.getByLabel('Password').fill('Gst@12345');
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.locator('.user-chip .role')).toHaveText('SuperAdmin');

  await page.goto('/accounts/bank-accounts');
  const balance = /₹[\d,]+\.\d\d/.exec(await page.getByRole('row', { name: /HDFC Current/ }).innerText())![0];

  const menu = page.getByRole('navigation', { name: 'Main menu' });
  await menu.getByRole('button', { name: 'Ledgers' }).click();
  await menu.getByRole('link', { name: 'General Ledger' }).click();
  const table = page.getByRole('table', { name: 'Trial balance' });
  await expect(table.getByRole('row', { name: /^HDFC Current/ })).toContainText(`${balance} Dr`);
  const closing = async (name: RegExp) => (await table.getByRole('row', { name }).getByRole('cell').last().innerText()).trim();
  expect(await closing(/^Total Dr/)).toBe(await closing(/^Total Cr/));

  await page.getByRole('searchbox', { name: 'Find a ledger' }).fill('karnataka');
  await table.getByRole('link', { name: 'Karnataka Irrigation Ltd' }).click();
  await expect(page.getByRole('heading', { name: 'Karnataka Irrigation Ltd' })).toBeVisible();
  const [file] = await Promise.all([page.waitForEvent('download'), page.getByRole('button', { name: 'Download CSV' }).click()]);
  expect(readFileSync((await file.path())!, 'utf8')).toContain('SI-00002');
  await page.getByRole('table', { name: 'Entries' }).getByRole('link', { name: 'SI-00002' }).click();
  await expect(page.getByRole('heading', { name: /SI-00002/ })).toBeVisible();
  await page.goBack();
  await expect(page.getByRole('table', { name: 'Entries' })).toBeVisible();
});
