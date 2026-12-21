import { expect, test, type Download, type Page } from '@playwright/test';
import { readFileSync } from 'node:fs';

/** GSTR-1 and Tally Upload with the GST demo organization of the dev seed (GstDemoData.cs). Reads only. */
async function login(page: Page, email: string, password: string) {
  await page.goto('/login');
  await page.getByLabel('Email').fill(email);
  await page.getByLabel('Password').fill(password);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.locator('.user-chip .role')).toHaveText('SuperAdmin');
}
const text = async (d: Download) => readFileSync((await d.path())!, 'utf8');
const save = async (page: Page, button: string) => {
  const [d] = await Promise.all([page.waitForEvent('download'), page.getByRole('button', { name: button }).click()]);
  return d;
};

/** The month with the dummy data: the one before the month it was seeded in. */
async function seededMonth(page: Page) {
  const list: { items: { number: string; invoiceDate: string }[] } = await (await page.request.get('/api/sales-invoices?search=SI-00001')).json();
  return list.items.find((i) => i.number === 'SI-00001')!.invoiceDate.slice(0, 7);
}

test('GSTR-1: every table from the demo documents, the file, and the checks', async ({ page }) => {
  await login(page, 'gst@demo.com', 'Gst@12345');
  const month = await seededMonth(page);
  const menu = page.getByRole('navigation', { name: 'Main menu' });
  await menu.getByRole('button', { name: 'Reports' }).click();
  await menu.getByRole('button', { name: 'GST & Tally' }).click();
  await menu.getByRole('link', { name: 'GSTR-1' }).click();
  await page.getByRole('combobox', { name: 'Month' }).selectOption(month);
  const summary = page.getByRole('table', { name: 'GSTR-1 summary' });
  await expect(summary.getByRole('row', { name: /Registered customers \(B2B\)/ })).toContainText('₹1,48,530.00');
  for (const table of ['4A', '5', '6A', '7', '8', '9B']) await expect(summary.getByRole('cell', { name: table, exact: true }).first()).toBeVisible();

  const file = await save(page, 'Download JSON');
  expect(file.suggestedFilename()).toBe(`GSTR1_27AAACD0000A1ZV_${month.slice(5)}${month.slice(0, 4)}.json`);
  expect(Object.keys(JSON.parse(await text(file)))).toEqual(
    ['gstin', 'fp', 'version', 'hash', 'b2b', 'b2cl', 'b2cs', 'exp', 'cdnr', 'cdnur', 'nil', 'doc_issue', 'hsn']);

  // The month after it has an invoice with mistakes: no file until they are corrected.
  const next = await page.getByRole('combobox', { name: 'Month' }).locator(`option:has(+ option[value="${month}"])`).getAttribute('value');
  await page.getByRole('combobox', { name: 'Month' }).selectOption(next);
  await expect(page.getByRole('region', { name: 'Checks' })).toContainText('Gasket kit has no valid HSN');
  await expect(page.getByRole('button', { name: 'Download JSON' })).toBeDisabled();
});

test('Tally upload: ledgers and balanced vouchers', async ({ page }) => {
  await login(page, 'gst@demo.com', 'Gst@12345');
  const month = await seededMonth(page);
  await page.goto('/reports/tally');
  await page.getByLabel('From').fill(`${month}-01`);
  await page.getByLabel('To', { exact: true }).fill(`${month}-28`);
  await expect(page.getByRole('table', { name: 'Voucher types' })).toContainText('Purchase');
  await expect(page.getByRole('table', { name: 'Ledgers' })).toContainText('Chennai Steel Mills');
  await expect(page.getByRole('table', { name: 'Voucher types' })).toContainText('Contra');
  await expect(page.getByRole('table', { name: 'Ledgers' })).toContainText('HDFC Current');
  expect(await text(await save(page, '1. Download ledgers'))).toContain('<PARENT>Sundry Debtors</PARENT>');
  const xml = await text(await save(page, '2. Download vouchers'));
  const vouchers = xml.split('<VOUCHER ').slice(1);
  expect(vouchers).toHaveLength(19);
  for (const v of vouchers) {
    const entries = v.split('<ALLLEDGERENTRIES.LIST>').slice(1).map((e) => Number(/<AMOUNT>(.*?)<\/AMOUNT>/.exec(e)![1]));
    expect(entries.reduce((a, b) => a + b, 0)).toBeCloseTo(0, 2);
  }
});

test('Without the plan both screens lead to the plans', async ({ page }) => {
  // An organization of its own: the demo company may have bought a plan.
  await page.goto('/login');
  const stamp = Date.now();
  const res = await page.request.post('/api/auth/register', { headers: { 'X-ERP-Client': 'web' },
    data: { organizationName: `E2E Free ${stamp}`, email: `free${stamp}@e2e.test`, password: 'Passw0rd!', fullName: 'Free Owner' } });
  expect(res.ok()).toBeTruthy();
  await page.evaluate((u) => localStorage.setItem('erp.user', JSON.stringify(u)), (await res.json()).user);
  for (const route of ['/reports/gstr1', '/reports/tally']) {
    await page.goto(route);
    await expect(page.getByRole('link', { name: 'See the plans' })).toBeVisible();
  }
});
