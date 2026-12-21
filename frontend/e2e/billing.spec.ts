import { expect, test, type APIRequestContext } from '@playwright/test';

/**
 * Free plan → locked buttons → pay for Pro (simulated without Razorpay keys) → e-invoice, e-way bill and print.
 * Works in an organization of its own, so the demo company keeps its plan. Needs the Development environment.
 */
const post = async <T,>(api: APIRequestContext, url: string, data?: unknown): Promise<T> => {
  const res = await api.post(url, { data, headers: { 'X-ERP-Client': 'web' } });
  expect(res.ok(), `${url}: ${await res.text()}`).toBeTruthy();
  return res.status() === 204 ? (undefined as T) : res.json();
};

test('Plans: the e-way bill and e-invoice buttons unlock once Pro is paid', async ({ page }) => {
  const stamp = Date.now();
  await page.goto('/login');
  const api = page.request; // shares the page's cookies
  const { user } = await post<{ user: unknown }>(api, '/api/auth/register',
    { organizationName: `E2E Plans ${stamp}`, email: `plans${stamp}@e2e.test`, password: 'Passw0rd!', fullName: 'Plan Owner' });
  await page.evaluate((u) => localStorage.setItem('erp.user', JSON.stringify(u)), user);

  const item = await post<{ id: string }>(api, '/api/products', { sku: `V-${stamp}`, name: 'Ball valve', unitPrice: 500, stockQuantity: 0,
    itemType: 'Finished Good', hsnCode: '8481', taxRate: 18 });
  const customer = await post<{ id: string }>(api, '/api/customers', { name: 'Acme Traders', address: '7 Main Road', city: 'Bengaluru', state: 'Karnataka',
    postalCode: '560001', country: 'India', taxId: '29ABCDE1234F1Z5', paymentTermsDays: 30 });
  const stores: { id: string; isDefault: boolean }[] = await (await api.get('/api/stores')).json();
  const storeId = stores.find((s) => s.isDefault)!.id;
  const receipt = await post<{ id: string }>(api, '/api/stock-entries', { type: 'Receipt', targetStoreId: storeId, lines: [{ productId: item.id, quantity: 10, rate: 100 }] });
  await post(api, `/api/stock-entries/${receipt.id}/submit`);
  const invoice = await post<{ id: string; number: string }>(api, '/api/sales-invoices', { customerId: customer.id, storeId,
    lines: [{ productId: item.id, quantity: 2, rate: 500 }] });
  await post(api, `/api/sales-invoices/${invoice.id}/submit`);

  // Free: both buttons are there, locked, and lead to the plans.
  await page.goto(`/sales/invoices/${invoice.id}`);
  await expect(page.getByRole('link', { name: /E-Way Bill/ })).toBeVisible();
  await page.getByRole('link', { name: /E-Invoice/ }).click();
  await expect(page.getByText('Your plan: Free')).toBeVisible();
  await expect(page.getByRole('radio', { name: /GSTR-1/ })).toBeEnabled();

  await page.getByRole('button', { name: 'Choose Pro', exact: true }).click();
  // Simulated payments (SIMULATE_PAYMENTS=1) have no payment page to open: checking the payment receives it.
  await expect(page.getByText(/Payments are simulated on this server/)).toBeVisible();
  await expect(page.getByRole('link', { name: 'Open the payment page' })).toHaveCount(0);
  await page.getByRole('button', { name: /I've paid/ }).click();
  await expect(page.getByRole('status')).toContainText('Payment received');
  await expect(page.getByText(/Your plan: Pro until/)).toBeVisible();

  // The portals want the company's address in parts: the screen says where to enter it.
  await page.goto(`/sales/invoices/${invoice.id}`);
  page.on('dialog', (d) => void d.accept());
  await page.getByRole('button', { name: 'E-Invoice' }).click();
  await expect(page.getByRole('region', { name: 'E-invoice and e-way bill' }).getByRole('alert')).toContainText('Settings › Company');
  await page.goto('/settings/company');
  const form = page.getByRole('form', { name: 'Company' });
  await form.getByLabel('GSTIN').fill('27ABCDE1234F1Z5');
  await form.getByLabel('Address').fill('Plot 1, MIDC');
  await form.getByLabel('City').fill('Pune');
  await form.getByLabel('PIN code').fill('411019');
  await form.getByLabel('State').fill('Maharashtra');
  await form.getByRole('button', { name: 'Save company' }).click();
  await expect(form.getByText(/Company details saved/)).toBeVisible();

  await page.goto(`/sales/invoices/${invoice.id}`);
  await page.getByRole('button', { name: 'E-Invoice' }).click();
  await expect(page.getByText(/IRN [0-9a-f]{64}/)).toBeVisible();
  await page.getByRole('button', { name: 'E-Way Bill' }).click();
  await page.getByLabel('Vehicle no.').fill('MH12AB1234');
  await page.getByRole('button', { name: 'Generate e-way bill' }).click();
  await expect(page.getByText(/No\. \d{12}/)).toBeVisible();

  await page.goto(`/sales/invoices/${invoice.id}/print`);
  await expect(page.getByRole('img', { name: 'E-invoice QR code' })).toBeVisible();
  await expect(page.getByText('TEST DOCUMENT: NO LEGAL VALUE')).toBeVisible();
});
