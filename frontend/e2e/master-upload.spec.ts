import { readFile } from 'node:fs/promises';
import { expect, test } from '@playwright/test';

/** Excel Upload with the demo organization: its own downloaded files go back in. Adds nothing. */
test('The downloaded sheets can be uploaded again', async ({ page }) => {
  await page.goto('/login');
  await page.getByLabel('Email').fill('admin@demo.com');
  await page.getByLabel('Password').fill('Admin@123');
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.locator('.user-chip .role')).toHaveText('SuperAdmin');

  const menu = page.getByRole('navigation', { name: 'Main menu' });
  await menu.getByRole('button', { name: 'Master', exact: true }).click();
  await menu.getByRole('button', { name: 'General' }).click();
  await expect(menu.getByRole('link', { name: 'Excel Upload' })).toBeVisible();
  await page.goto('/master/items');
  await page.getByRole('link', { name: 'Upload from Excel' }).click();
  await expect(page.getByLabel('Master', { exact: true })).toHaveValue('items');
  const download = async (name: string) => {
    const [file] = await Promise.all([page.waitForEvent('download'), page.getByRole('button', { name }).click()]);
    return { name: file.suggestedFilename(), buffer: await readFile((await file.path())!), mimeType: '' };
  };

  // The empty sheet has nothing to check.
  await page.getByLabel('Excel file').setInputFiles(await download('Download empty sheet'));
  await expect(page.getByRole('alert')).toContainText('no rows below the headers');

  const full = await download('Download with current data');
  expect(full.name).toMatch(/^items_\d{4}-\d\d-\d\d\.xlsx$/);
  await page.getByLabel('Excel file').setInputFiles(full);
  const result = page.getByRole('region', { name: 'Result of the check' });
  await expect(result).toContainText('already there and left out');
  await expect(result.getByRole('heading')).toHaveText('3. Nothing to import');
  await page.getByLabel('Change records that are already there').check();
  await expect(result).toContainText('without a change');
  await expect(page.getByRole('button', { name: /^Import/ })).toHaveCount(0);

  await page.getByLabel('Master', { exact: true }).selectOption('customers');
  await page.getByLabel('Excel file').setInputFiles(await download('Download with current data'));
  await expect(result).toContainText('already there and left out');

  // A file of another master is recognized as such.
  await page.getByLabel('Master', { exact: true }).selectOption('materials');
  await page.getByLabel('Excel file').setInputFiles(full);
  await expect(page.getByRole('alert')).toContainText('This is the sheet for Items');
});
