import { expect, test, type APIRequestContext } from '@playwright/test';

/**
 * Accounts: plan → bank account → expense bill → payment less TDS → advance → transfer → ticking off → cancelling.
 * In an organization of its own, so the demo company keeps its plan and the GST demo organization its figures.
 */
const post = async <T,>(api: APIRequestContext, url: string, data?: unknown): Promise<T> => {
  const res = await api.post(url, { data, headers: { 'X-ERP-Client': 'web' } });
  expect(res.ok(), `${url}: ${await res.text()}`).toBeTruthy();
  return res.status() === 204 ? (undefined as T) : res.json();
};

test('Bank transactions: from the plan to a paid bill and a checked statement', async ({ page }) => {
  const stamp = Date.now();
  await page.goto('/login');
  const api = page.request; // shares the page's cookies
  const { user } = await post<{ user: unknown }>(api, '/api/auth/register',
    { organizationName: `E2E Bank ${stamp}`, email: `bank${stamp}@e2e.test`, password: 'Passw0rd!', fullName: 'Bank Owner' });
  await page.evaluate((u) => localStorage.setItem('erp.user', JSON.stringify(u)), user);
  await post(api, '/api/vendors', { name: 'Landlord', state: 'Maharashtra', country: 'India', paymentTermsDays: 10 });

  // Free: the screen says what is missing.
  await page.goto('/cash-flow/payments');
  await expect(page.getByRole('region', { name: 'Plan needed' })).toContainText('Pro Max');
  const payment = await post<{ id: string }>(api, '/api/billing/checkout', { plan: 'ProMax', bundle: null });
  await post(api, `/api/billing/payments/${payment.id}/sync`); // simulated without Razorpay keys

  const menu = page.getByRole('navigation', { name: 'Main menu' });
  await page.reload(); // the menu stays open at Accounts
  await menu.getByRole('button', { name: 'Banking' }).click();
  await menu.getByRole('link', { name: 'Bank Accounts' }).click();
  const account = async (name: string, type: string, opening: string) => {
    await page.getByRole('button', { name: 'Add account' }).click();
    const form = page.getByRole('form', { name: 'Add account' });
    await form.getByLabel('Name').fill(name);
    await form.getByRole('combobox', { name: 'Type' }).selectOption(type);
    await form.getByLabel('Opening balance').fill(opening);
    await form.getByRole('button', { name: 'Save' }).click();
    await expect(page.getByRole('row', { name: new RegExp(name) })).toBeVisible();
  };
  await account('Cash box', 'Cash', '0');
  await account('Main bank', 'Bank', '50000');

  // Book the rent: 10,000 + 18% GST.
  await page.goto('/accounts/expense-bills/new');
  await page.getByRole('combobox', { name: 'Vendor' }).selectOption({ label: 'Landlord' });
  await page.getByRole('combobox', { name: 'Expense' }).fill('Rent');
  await page.getByLabel('Vendor bill no.').fill('R-1');
  await page.getByLabel('Description 1').fill('Factory rent');
  await page.getByLabel('Amount 1').fill('10000');
  await expect(page.getByRole('table', { name: 'Totals' })).toContainText('₹11,800.00');
  await page.getByRole('button', { name: 'Book bill' }).click();
  await expect(page.getByRole('heading', { name: /EXP\/001/ })).toBeVisible();

  // Pay it less 10% TDS, with 500 too much as an advance. The bank is offered before the cash box.
  await page.getByRole('link', { name: 'Pay', exact: true }).click();
  await expect(page.getByRole('combobox', { name: 'Account' })).toHaveValue(/.+/);
  await expect(page.getByRole('combobox', { name: 'Account' }).locator('option:checked')).toHaveText('Main bank');
  await page.getByLabel(/^Amount EXP/).fill('10800');
  await page.getByLabel(/^Deduction EXP/).fill('1000');
  await page.getByLabel('Amount', { exact: true }).fill('11300');
  await expect(page.getByText(/Advance: ₹500\.00/)).toBeVisible();
  await page.getByLabel('Reference').fill('UTR-E2E');
  await page.getByRole('button', { name: 'Record payment' }).click();
  await expect(page.getByRole('heading', { name: /PMT\/001/ })).toBeVisible();
  await page.getByRole('link', { name: /EXP\/001/ }).click();
  await expect(page.getByText('Paid in full.')).toBeVisible();

  // A paid bill can't be cancelled.
  page.on('dialog', (d) => void d.accept());
  await page.getByRole('button', { name: 'Cancel bill' }).click();
  await expect(page.getByRole('alert')).toContainText('is set against this document');

  // Cash drawn, then the statement compared with the bank's.
  await page.goto('/accounts/bank-transactions');
  await page.getByRole('button', { name: 'Transfer between accounts' }).click();
  const transfer = page.getByRole('form', { name: 'Transfer' });
  await transfer.getByRole('combobox', { name: 'To account' }).selectOption({ label: 'Cash box' });
  await transfer.getByLabel('Amount').fill('2000');
  await transfer.getByRole('button', { name: 'Record transfer' }).click();
  await expect(page.getByRole('status')).toContainText('Transfer recorded.');
  const balances = page.getByRole('region', { name: 'Balances today' });
  await expect(balances).toContainText('₹36,700.00'); // 50,000 - 11,300 - 2,000
  await page.getByRole('checkbox', { name: /PMT\/001.* is on the bank statement/ }).click();
  await expect(balances).toContainText('₹38,700.00'); // the transfer isn't there yet
  await page.getByRole('combobox', { name: 'Account' }).selectOption({ label: 'Cash box' });
  await expect(balances).toContainText('₹2,000.00');

  // Cancelling needs the tick off first; then the bill is open again.
  await page.goto('/cash-flow/payments');
  await page.getByRole('link', { name: /PMT\/001/ }).click();
  await page.getByRole('button', { name: 'Cancel payment' }).click();
  await expect(page.getByRole('alert')).toContainText('take the tick off first');
  await page.goto('/accounts/bank-transactions');
  await page.getByRole('checkbox', { name: /PMT\/001.* is on the bank statement/ }).click();
  await expect(page.getByRole('status')).toContainText('tick taken off');
  await page.goto('/cash-flow/payments');
  await page.getByRole('link', { name: /PMT\/001/ }).click();
  await page.getByRole('button', { name: 'Cancel payment' }).click();
  await expect(page.getByText('Cancelled: none of this counts any more.')).toBeVisible();
  await page.goto('/cash-flow/payments');
  await expect(page.getByRole('table', { name: 'Bills to pay' }).getByRole('row', { name: /EXP\/001/ })).toContainText('₹11,800.00');
});
