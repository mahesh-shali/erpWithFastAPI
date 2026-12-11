import { expect, test, type Page } from '@playwright/test';

/**
 * Sales flow against the real stack (demo data): Item → Customer P.O. → Work Order → Sales Invoice → print.
 * Uses a new item and cancels everything it submits, so demo stock is unchanged (cancelled documents stay, as in any ERP).
 */
async function login(page: Page, email = 'admin@demo.com', password = 'Admin@123', role = 'SuperAdmin') {
  await page.goto('/login');
  await page.getByLabel('Email').fill(email);
  await page.getByLabel('Password').fill(password);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.locator('.user-chip .role')).toHaveText(role);
}

const accept = (page: Page) => page.once('dialog', (d) => d.accept());

test('item → P.O. → production → invoice → print, then everything cancelled', async ({ page }) => {
  const sku = `E2E-${Date.now().toString().slice(-6)}`;
  await login(page);

  // 1. Master › Inventory › Items: a finished good with GST 18%
  await page.goto('/master/items');
  await page.getByRole('button', { name: 'Add item' }).click();
  const itemForm = page.getByRole('form', { name: 'Add item' });
  await itemForm.getByLabel('SKU').fill(sku);
  await itemForm.getByLabel('Name').fill(`Valve ${sku}`);
  await itemForm.getByLabel('Price').fill('500');
  await itemForm.getByLabel('HSN / SAC code').fill('8481');
  await itemForm.getByRole('button', { name: 'Save' }).click();
  await expect(itemForm).toBeHidden();
  await page.getByRole('searchbox').fill(sku);                                   // the list shows the first 25 by name
  await expect(page.getByRole('row', { name: new RegExp(sku) })).toBeVisible();

  // 2. Customer P.O. for 3, authorized (= confirmed) in Planning › Authorisation
  await page.goto('/sales/customer-po/new');
  const customer = page.getByRole('combobox', { name: 'Customer' });
  await expect(customer.locator('option')).not.toHaveCount(1);
  await customer.selectOption({ index: 1 });
  await page.getByLabel('Customer P.O. no.').fill(`PO-${sku}`);
  await page.getByRole('combobox', { name: 'Item 1' }).selectOption({ label: `${sku} · Valve ${sku}` });
  await page.getByRole('spinbutton', { name: 'Quantity 1' }).fill('3');
  await expect(page.getByRole('table', { name: 'Items' })).toContainText('₹1,770.00');       // 1500 + 18%
  await page.getByRole('button', { name: 'Save draft' }).click();
  await expect(page.getByRole('status')).toContainText('waits for authorisation');
  await expect(page.getByRole('heading', { level: 1 })).toContainText(/CPO-\d{5}/);
  const poNumber = (await page.getByRole('heading', { level: 1 }).innerText()).match(/CPO-\d{5}/)![0];
  const poUrl = page.url();
  await page.goto('/planning/authorisation');
  await page.getByRole('button', { name: `Authorize ${poNumber}` }).click();
  await expect(page.getByRole('status')).toContainText(`${poNumber} authorized.`);
  await page.goto(poUrl);
  await expect(page.getByRole('heading', { level: 1 })).toContainText('Confirmed');

  // 3. Production for the line (no materials, ₹300 labour → ₹100 each)
  await page.getByRole('link', { name: 'Produce line 1' }).click();
  await expect(page.getByRole('spinbutton', { name: 'Quantity' })).toHaveValue('3');
  await page.getByLabel('Labour & overhead cost').fill('300');
  await page.getByRole('button', { name: 'Save draft' }).click();
  await page.getByRole('button', { name: 'Complete production' }).click();
  await expect(page.getByRole('status')).toContainText('Production completed');
  await expect(page.getByRole('region', { name: 'Production cost' })).toContainText('₹100.00');
  const woUrl = page.url();

  // 4. Stock details: 3 on hand, 3 committed
  await page.goto('/inventory/stock-details');
  await page.getByRole('searchbox').fill(sku);
  await expect(page.getByRole('row', { name: new RegExp(sku) })).toContainText('3');

  // 5. Invoice from the P.O., issued
  await page.goto(poUrl);
  await page.getByRole('link', { name: 'Create invoice' }).click();
  await expect(page.getByRole('spinbutton', { name: 'Quantity 1' })).toHaveValue('3');
  await page.getByRole('button', { name: 'Save draft' }).click();
  await page.getByRole('button', { name: 'Issue invoice' }).click();
  await expect(page.getByRole('status')).toContainText('Invoice issued');
  const invoiceUrl = page.url();
  await page.goto(poUrl);
  await expect(page.getByRole('heading', { level: 1 })).toContainText('Completed');

  // 6. Print layout
  await page.goto(`${invoiceUrl}/print`);
  const doc = page.getByRole('article', { name: 'Tax invoice' });
  await expect(doc).toContainText('Tax Invoice');
  await expect(doc).toContainText('Rupees One Thousand Seven Hundred Seventy Only');
  await expect(doc).toContainText(`PO-${sku}`);

  // 7. Clean up: cancel invoice, work order and P.O.; deactivate the item
  await page.goto(invoiceUrl);
  accept(page);
  await page.getByRole('button', { name: 'Cancel invoice' }).click();
  await expect(page.getByRole('status')).toContainText('Cancelled');
  await page.goto(woUrl);
  accept(page);
  await page.getByRole('button', { name: 'Cancel work order' }).click();
  await expect(page.getByRole('status')).toContainText('reversed');
  await page.goto(poUrl);
  accept(page);
  await page.getByRole('button', { name: 'Cancel P.O.' }).click();
  await expect(page.getByRole('status')).toContainText('Cancelled');
  await page.goto('/master/items');
  await page.getByRole('searchbox').fill(sku);
  await page.getByRole('row', { name: new RegExp(sku) }).getByRole('button', { name: 'Edit' }).click();
  await page.getByRole('form', { name: /Edit/ }).getByLabel('Active').uncheck();
  await page.getByRole('form', { name: /Edit/ }).getByRole('button', { name: 'Save' }).click();
  await expect(page.getByRole('row', { name: new RegExp(sku) })).toContainText('Inactive');
});

test('User role: raises customer P.O.s but has no invoices or work orders', async ({ page }) => {
  await login(page, 'staff@demo.com', 'Staff@1234', 'User');
  await page.goto('/sales/customer-po');
  await expect(page.getByRole('link', { name: 'New P.O.' })).toBeVisible();
  await page.goto('/inventory/stock-details');
  await expect(page.getByRole('heading', { name: 'Stock details' })).toBeVisible();
  await page.goto('/sales/invoices');
  await expect(page.getByRole('heading', { name: 'No access' })).toBeVisible();
  await page.goto('/production/work-orders');
  await expect(page.getByRole('heading', { name: 'No access' })).toBeVisible();
  await page.goto('/sales/delivery-challans');
  await expect(page.getByRole('link', { name: 'New challan' })).toBeVisible();
});

test('P.O. → produced → dispatched on a delivery challan → invoiced from it (no second stock move), then cancelled', async ({ page }) => {
  const sku = `E2D-${Date.now().toString().slice(-6)}`;
  await login(page);
  await page.goto('/master/items');
  await page.getByRole('button', { name: 'Add item' }).click();
  const itemForm = page.getByRole('form', { name: 'Add item' });
  await itemForm.getByLabel('SKU').fill(sku);
  await itemForm.getByLabel('Name').fill(`Pump ${sku}`);
  await itemForm.getByLabel('Price').fill('1000');
  await itemForm.getByRole('button', { name: 'Save' }).click();
  await expect(itemForm).toBeHidden();

  // Confirmed P.O. for 3, produced (₹300 labour → ₹100 each)
  await page.goto('/sales/customer-po/new');
  const customer = page.getByRole('combobox', { name: 'Customer' });
  await expect(customer.locator('option')).not.toHaveCount(1);
  await customer.selectOption({ index: 1 });
  await page.getByLabel('Customer P.O. no.').fill(`PO-${sku}`);
  await page.getByRole('combobox', { name: 'Item 1' }).selectOption({ label: `${sku} · Pump ${sku}` });
  await page.getByRole('spinbutton', { name: 'Quantity 1' }).fill('3');
  await page.getByRole('button', { name: 'Save draft' }).click();
  await expect(page.getByRole('heading', { level: 1 })).toContainText(/CPO-\d{5}/);
  const poNumber = (await page.getByRole('heading', { level: 1 }).innerText()).match(/CPO-\d{5}/)![0];
  const poUrl = page.url();
  await page.goto('/planning/authorisation');
  await page.getByRole('button', { name: `Authorize ${poNumber}` }).click();
  await expect(page.getByRole('status')).toContainText(`${poNumber} authorized.`);
  await page.goto(poUrl);
  await page.getByRole('link', { name: 'Produce line 1' }).click();
  await expect(page.getByRole('spinbutton', { name: 'Quantity' })).toHaveValue('3');
  await page.getByLabel('Labour & overhead cost').fill('300');
  await page.getByRole('button', { name: 'Save draft' }).click();
  await page.getByRole('button', { name: 'Complete production' }).click();
  await expect(page.getByRole('status')).toContainText('Production completed');
  const woUrl = page.url();

  // Dispatch 2 of the 3 on a delivery challan
  await page.goto(poUrl);
  await page.getByRole('link', { name: 'Dispatch' }).click();
  const qty = page.getByRole('spinbutton', { name: 'Dispatch line 1' });
  await expect(qty).toHaveValue('3');
  await qty.fill('2');
  await page.getByLabel('Vehicle no.').fill('MH12 E2E 1');
  await page.getByRole('button', { name: 'Save draft' }).click();
  await expect(page.getByRole('heading', { level: 1 })).toContainText(/DC\/\d{3}\/\d{4}-\d{2}/);
  await page.getByRole('button', { name: 'Submit' }).click();
  await expect(page.getByRole('status')).toContainText('Submitted');
  await expect(page.getByRole('table', { name: 'Goods' })).toContainText('₹200.00');
  const dcUrl = page.url();

  // Invoice made from the challan
  await page.getByRole('link', { name: 'Create invoice' }).click();
  await expect(page.getByRole('spinbutton', { name: 'Quantity 1' })).toHaveValue('2');
  await expect(page.getByRole('combobox', { name: 'Issue from store' })).toBeDisabled();
  await page.getByRole('button', { name: 'Save draft' }).click();
  await page.getByRole('button', { name: 'Issue invoice' }).click();
  await expect(page.getByRole('status')).toContainText('Invoice issued for the delivery challan');
  await expect(page.getByText(/Cost of goods ₹200.00/)).toBeVisible();
  const invoiceUrl = page.url();

  // Stock: 1 left on hand, 1 still committed
  await page.goto('/inventory/stock-details');
  await page.getByRole('searchbox').fill(sku);
  await expect(page.getByRole('row', { name: new RegExp(sku) })).toContainText('1');

  // Clean up: invoice, challan, work order, P.O.
  await page.goto(invoiceUrl);
  accept(page);
  await page.getByRole('button', { name: 'Cancel invoice' }).click();
  await expect(page.getByRole('status')).toContainText('Cancelled');
  await page.goto(dcUrl);
  accept(page);
  await page.getByRole('button', { name: 'Cancel challan' }).click();
  await expect(page.getByRole('status')).toContainText('back in stock');
  await page.goto(woUrl);
  accept(page);
  await page.getByRole('button', { name: 'Cancel work order' }).click();
  await expect(page.getByRole('status')).toContainText('reversed');
  await page.goto(poUrl);
  accept(page);
  await page.getByRole('button', { name: 'Cancel P.O.' }).click();
  await expect(page.getByRole('status')).toContainText('Cancelled');
});

test('quotation → authorized → customer P.O. made from it (Won) → P.O. deleted (Open again) → marked lost', async ({ page }) => {
  await login(page);
  await page.goto('/sales/quotations');
  await page.getByRole('link', { name: 'New quotation' }).click();
  const customer = page.getByRole('combobox', { name: 'Customer' });
  await expect(customer.locator('option')).not.toHaveCount(1);
  await customer.selectOption({ index: 1 });
  const item = page.getByRole('combobox', { name: 'Item 1' });
  await expect(item.locator('option').nth(1)).toBeAttached();
  await item.selectOption({ index: 1 });
  await page.getByRole('spinbutton', { name: 'Quantity 1' }).fill('2');
  await page.getByRole('spinbutton', { name: 'Rate 1' }).fill('400');
  await page.getByLabel('Enquiry ref.').fill(`RFQ-${Date.now()}`);
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByRole('status')).toContainText('waits for authorisation');
  const number = (await page.getByRole('heading', { level: 1 }).innerText()).match(/QT\/\d{3}\/\d{4}-\d{2}/)![0];

  // The SuperAdmin may approve: Authorize on the quotation itself.
  await page.getByRole('button', { name: 'Authorize' }).click();
  await expect(page.getByRole('status')).toContainText('Authorized');
  await page.getByRole('link', { name: 'Make customer P.O.' }).click();
  await expect(page.getByRole('link', { name: number })).toBeVisible();
  await expect(page.getByRole('spinbutton', { name: 'Rate 1' })).toHaveValue('400');
  await page.getByLabel('Customer P.O. no.').fill(`E2E-${Date.now()}`);
  await page.getByRole('button', { name: 'Save draft' }).click();
  await expect(page.getByRole('status')).toContainText('waits for authorisation');

  await page.getByRole('link', { name: number }).click();
  await expect(page.getByRole('heading', { level: 1 })).toContainText('Won');
  await page.getByRole('link', { name: /CPO-\d{5}/ }).click();
  accept(page);
  await page.getByRole('button', { name: 'Delete draft' }).click();
  await expect(page.getByRole('heading', { name: 'Customer P.O.' })).toBeVisible();

  await page.goto('/sales/quotations');
  await page.getByRole('link', { name: number }).click();
  await expect(page.getByRole('heading', { level: 1 })).toContainText('Open');
  await page.getByRole('button', { name: 'Mark lost' }).click();
  await page.getByLabel('Why was it lost?').fill('E2E: customer chose another supplier');
  await page.getByRole('form', { name: 'Mark quotation lost' }).getByRole('button', { name: 'Mark lost' }).click();
  await expect(page.getByRole('note')).toContainText('Lost: E2E');
});

test('lead → linked to a customer → enquiry → feasibility study → quotation (enquiry Quoted) → quotation deleted (Open again) → regretted', async ({ page }) => {
  await login(page);
  // The feasibility questions come from Master › General › Checklists; a new organization starts from the standard set.
  await page.goto('/master/checklists');
  await expect(page.getByRole('heading', { level: 1, name: 'Checklists' })).toBeVisible();
  const standard = page.getByRole('button', { name: 'Add standard questions' });
  await expect(page.getByRole('table', { name: 'Feasibility questions' }).locator('tbody tr').or(standard).first()).toBeVisible();
  if (await standard.isVisible()) await standard.click();
  await expect(page.getByRole('table', { name: 'Feasibility questions' }).locator('tbody tr').first()).toBeVisible();

  const company = `E2E Lead ${Date.now()}`;
  await page.goto('/sales/leads');
  await page.getByRole('link', { name: 'New lead' }).click();
  await page.getByLabel('Company').fill(company);
  await page.getByLabel('City').fill('Nashik');
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByRole('status')).toContainText('Saved');
  // Link to an existing customer: creating one would change the seeded customer count other tests rely on
  // (creating is covered by CrmTests and CrmPages.test.tsx).
  await page.getByRole('button', { name: 'Convert to customer' }).click();
  const convertTo = page.getByRole('combobox', { name: 'Convert to' });
  await expect(convertTo.locator('option').nth(1)).toBeAttached();
  await convertTo.selectOption({ index: 1 });
  const customerName = (await convertTo.locator('option:checked').innerText()).replace(/^Link to /, '').split(' · ')[0];
  await page.getByRole('form', { name: 'Convert lead' }).getByRole('button', { name: 'Convert' }).click();
  await expect(page.getByRole('status')).toContainText('Converted');

  await page.getByRole('link', { name: 'New enquiry' }).click();
  const item = page.getByRole('combobox', { name: 'Item 1' });
  await expect(item.locator('option').nth(1)).toBeAttached();
  await expect(page.getByRole('combobox', { name: 'Customer' }).locator('option:checked')).toContainText(customerName);
  await item.selectOption({ index: 1 });
  await page.getByRole('spinbutton', { name: 'Quantity 1' }).fill('5');
  await page.getByRole('spinbutton', { name: 'Target rate 1' }).fill('300');
  await page.getByLabel('Their ref. (RFQ no.)').fill(`RFQ-${Date.now()}`);
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByRole('status')).toContainText('Saved');
  const number = (await page.getByRole('heading', { level: 1 }).innerText()).match(/EN\/\d{3}\/\d{4}-\d{2}/)![0];

  const study = page.getByRole('region', { name: 'Feasibility study' });
  const answers = study.getByRole('combobox', { name: /^Answer \d+$/ });
  await expect(answers.first()).toBeVisible();
  for (let i = 0; i < await answers.count(); i++) await answers.nth(i).selectOption('Yes');
  await study.getByRole('radio', { name: 'Feasible', exact: true }).check();
  await study.getByRole('button', { name: 'Record feasibility' }).click();
  await expect(page.getByRole('status')).toContainText('feasible');

  await page.getByRole('link', { name: 'Make quotation' }).click();
  await expect(page.getByRole('link', { name: number })).toBeVisible();
  await expect(page.getByRole('spinbutton', { name: 'Rate 1' })).toHaveValue('300');
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByRole('status')).toContainText('waits for authorisation');
  await page.getByRole('link', { name: number }).click();
  await expect(page.getByRole('heading', { level: 1 })).toContainText('Quoted');
  await page.getByRole('region', { name: 'Quotations' }).getByRole('link', { name: /QT\/\d{3}/ }).click();
  accept(page);
  await page.getByRole('button', { name: 'Delete' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Quotations' })).toBeVisible();

  await page.goto('/sales/enquiries');
  await page.getByRole('link', { name: number }).click();
  await expect(page.getByRole('heading', { level: 1 })).toContainText('Open');
  await page.getByRole('button', { name: 'Regret' }).click();
  await page.getByLabel('Why are we not quoting?').fill('E2E: outside our range');
  await page.getByRole('form', { name: 'Regret enquiry' }).getByRole('button', { name: 'Regret' }).click();
  await expect(page.getByRole('note')).toContainText('Regretted: E2E');
});

test('customer P.O. authorized → contract review (with deviations) → risk analysis → P.O. cancelled', async ({ page }) => {
  await login(page);
  // Master › General › Checklists: the standard questions, once per organization.
  await page.goto('/master/checklists');
  for (const kind of ['Contract Review', 'Risk Analysis']) {
    await page.getByRole('combobox', { name: 'Checklist' }).selectOption(kind);
    const standard = page.getByRole('button', { name: 'Add standard questions' });
    const rows = page.getByRole('table', { name: `${kind} questions` }).locator('tbody tr');
    await expect(rows.or(standard).first()).toBeVisible();
    if (await standard.isVisible()) await standard.click();
    await expect(rows.first()).toBeVisible();
  }

  await page.goto('/sales/customer-po/new');
  const customer = page.getByRole('combobox', { name: 'Customer' });
  await expect(customer.locator('option')).not.toHaveCount(1);
  await customer.selectOption({ index: 1 });
  await page.getByLabel('Customer P.O. no.').fill(`CR-${Date.now()}`);
  const item = page.getByRole('combobox', { name: 'Item 1' });
  await expect(item.locator('option').nth(1)).toBeAttached();
  await item.selectOption({ index: 1 });
  await page.getByRole('spinbutton', { name: 'Quantity 1' }).fill('2');
  await page.getByRole('button', { name: 'Save draft' }).click();
  await expect(page.getByRole('status')).toContainText('waits for authorisation');
  await expect(page.getByRole('region', { name: 'Contract review' })).toHaveCount(0);
  await page.getByRole('button', { name: 'Authorize' }).click();
  await expect(page.getByRole('status')).toContainText('onfirmed');

  const review = page.getByRole('region', { name: 'Contract review' });
  const answers = review.getByRole('combobox', { name: /^Answer \d+$/ });
  await expect(answers.first()).toBeVisible();
  for (let i = 0; i < await answers.count(); i++) await answers.nth(i).selectOption('Yes');
  await review.getByRole('radio', { name: 'Accepted with Deviations' }).check();
  await review.getByLabel('Remarks', { exact: true }).fill('E2E: delivery in two lots');
  await review.getByRole('button', { name: 'Record contract review' }).click();
  await expect(page.getByRole('status')).toContainText('risk analysis next');

  const risk = page.getByRole('region', { name: 'Risk analysis' });
  const riskAnswers = risk.getByRole('combobox', { name: /^Answer \d+$/ });
  await expect(riskAnswers.first()).toBeVisible();
  for (let i = 0; i < await riskAnswers.count(); i++) await riskAnswers.nth(i).selectOption('N/A');
  await risk.getByRole('radio', { name: 'Low' }).check();
  await risk.getByRole('button', { name: 'Record risk analysis' }).click();
  await expect(page.getByRole('status')).toContainText('Risk analysis recorded');
  await expect(page.getByText(/Risk analysis by/)).toBeVisible();

  accept(page);
  await page.getByRole('button', { name: 'Cancel P.O.' }).click();
  await expect(page.getByRole('status')).toContainText('Cancelled');
  await expect(review.getByRole('button', { name: 'Record contract review' })).toHaveCount(0);
});

test('customer P.O. → proforma invoice with an advance → issued → printed → cancelled, then the P.O. cancelled', async ({ page }) => {
  await login(page);
  await page.goto('/sales/customer-po/new');
  const customer = page.getByRole('combobox', { name: 'Customer' });
  await expect(customer.locator('option')).not.toHaveCount(1);
  await customer.selectOption({ index: 1 });
  await page.getByLabel('Customer P.O. no.').fill(`PI-${Date.now()}`);
  const item = page.getByRole('combobox', { name: 'Item 1' });
  await expect(item.locator('option').nth(1)).toBeAttached();
  await item.selectOption({ index: 1 });
  await page.getByRole('spinbutton', { name: 'Quantity 1' }).fill('4');
  await page.getByRole('spinbutton', { name: 'Rate 1' }).fill('250');
  await page.getByRole('button', { name: 'Save draft' }).click();
  await expect(page.getByRole('status')).toContainText('waits for authorisation');
  await page.getByRole('button', { name: 'Authorize' }).click();
  await expect(page.getByRole('status')).toContainText('onfirmed');
  const poNumber = (await page.getByRole('heading', { level: 1 }).innerText()).match(/CPO-\d{5}/)![0];

  await page.getByRole('link', { name: 'Proforma invoice' }).click();
  await expect(page.getByRole('spinbutton', { name: 'Quantity line 1' })).toHaveValue('4');
  await page.getByRole('spinbutton', { name: 'Advance %' }).fill('25');
  await page.getByLabel('Payment terms').fill('E2E: 25% advance');
  await page.getByRole('button', { name: 'Save draft' }).click();
  await expect(page.getByRole('status')).toContainText('Issue it');
  await page.getByRole('button', { name: 'Issue' }).click();
  await expect(page.getByRole('status')).toContainText('Issued');
  const number = (await page.getByRole('heading', { level: 1 }).innerText()).match(/PI\/\d{3}\/\d{4}-\d{2}/)![0];

  await page.getByRole('link', { name: 'Print' }).click();
  const doc = page.getByRole('article', { name: 'Proforma invoice' });
  await expect(doc).toContainText(number);
  await expect(doc).toContainText('Advance payable');
  await page.getByRole('link', { name: `‹ Back to ${number}` }).click();

  // The P.O. lists it and can't be cancelled while it is live.
  await page.getByRole('link', { name: poNumber }).click();
  await expect(page.getByRole('link', { name: number })).toBeVisible();
  await page.getByRole('link', { name: number }).click();
  accept(page);
  await page.getByRole('button', { name: 'Cancel proforma' }).click();
  await expect(page.getByRole('status')).toContainText('Cancelled');
  await page.getByRole('link', { name: poNumber }).click();
  accept(page);
  await page.getByRole('button', { name: 'Cancel P.O.' }).click();
  await expect(page.getByRole('status')).toContainText('Cancelled');
});

test('currency with today\'s rate → export invoice under LUT in USD → printed → draft deleted', async ({ page }) => {
  await login(page);
  // Master › General › Currencies: USD (kept between runs) with a rate for today.
  await page.goto('/master/currencies');
  const currencies = page.getByRole('table', { name: 'Currencies' });
  // Wait for the list to load (a row, or the empty-list hint) before deciding whether USD needs adding.
  await expect(currencies.locator('tbody tr').first().or(page.getByText(/No currencies yet/))).toBeVisible();
  if (!(await currencies.getByRole('cell', { name: 'USD', exact: true }).isVisible())) {
    await page.getByRole('button', { name: 'Add currency' }).click();
    const form = page.getByRole('form', { name: 'Add currency' });
    await form.getByLabel('Code').fill('USD');
    await form.getByLabel('Name').fill('US Dollar');
    await form.getByLabel('Symbol').fill('$');
    await form.getByRole('button', { name: 'Save' }).click();
    await expect(form).toBeHidden();
  }
  await currencies.getByRole('row', { name: /USD/ }).getByRole('button', { name: 'Rates' }).click();
  const rates = page.getByRole('region', { name: 'USD rates' });
  await rates.getByRole('spinbutton', { name: 'Rate' }).fill('83.25');
  await rates.getByRole('button', { name: 'Save rate' }).click();
  await expect(currencies.getByRole('row', { name: /USD/ })).toContainText('83.25');

  // Export invoice: the rate comes from the master; rupee rate = $10 × 83.25, no GST under LUT.
  await page.goto('/sales/invoices/new?type=Export');
  await expect(page.getByRole('heading', { name: 'New export invoice' })).toBeVisible();
  const customer = page.getByRole('combobox', { name: 'Customer' });
  await expect(customer.locator('option')).not.toHaveCount(1);
  await customer.selectOption({ index: 1 });
  await page.getByRole('combobox', { name: 'Issue from store' }).selectOption({ index: 1 });
  await page.getByRole('combobox', { name: 'Currency' }).selectOption('USD');
  await expect(page.getByRole('spinbutton', { name: /Exchange rate/ })).toHaveValue('83.25');
  await page.getByLabel('Destination country').fill('Germany');
  await page.getByLabel('Port of discharge').fill('Hamburg');
  const item = page.getByRole('combobox', { name: 'Item 1' });
  await expect(item.locator('option').nth(1)).toBeAttached();
  await item.selectOption({ index: 1 });
  await page.getByRole('spinbutton', { name: 'Quantity 1' }).fill('2');
  await page.getByRole('spinbutton', { name: 'Foreign rate 1' }).fill('10');
  await expect(page.getByRole('table', { name: 'Items' })).toContainText('₹1,665.00');
  await page.getByRole('button', { name: 'Save draft' }).click();
  await expect(page.getByRole('heading', { level: 1 })).toContainText('Export USD');
  const number = (await page.getByRole('heading', { level: 1 }).innerText()).match(/SI-\d{5}/)![0];

  await page.getByRole('link', { name: 'Print' }).click();
  const doc = page.getByRole('article', { name: 'Tax invoice' });
  await expect(doc).toContainText('Export Invoice');
  await expect(doc).toContainText('USD @ ₹83.25');
  await expect(doc).toContainText('Port of discharge: Hamburg');
  await expect(doc).toContainText('without payment of IGST');
  await page.getByRole('link', { name: `‹ Back to ${number}` }).click();
  accept(page);
  await page.getByRole('button', { name: 'Delete draft' }).click();
  await expect(page.getByRole('table', { name: 'Sales invoices' })).toBeVisible();
});

test('issued invoice → credit note (sales return) → stock back → printed → blocks the invoice cancel until cancelled', async ({ page }) => {
  const sku = `E2E-CN-${Date.now().toString().slice(-6)}`;
  await login(page);
  // An item with 10 in the default store.
  await page.goto('/master/items');
  await page.getByRole('button', { name: 'Add item' }).click();
  const itemForm = page.getByRole('form', { name: 'Add item' });
  await itemForm.getByLabel('SKU').fill(sku);
  await itemForm.getByLabel('Name').fill(`Valve ${sku}`);
  await itemForm.getByLabel('Price').fill('500');
  await itemForm.getByLabel('Opening stock').fill('10');
  await itemForm.getByRole('button', { name: 'Save' }).click();
  await expect(itemForm).toBeHidden();

  // A direct invoice for 3, issued.
  await page.goto('/sales/invoices/new');
  const customer = page.getByRole('combobox', { name: 'Customer' });
  await expect(customer.locator('option')).not.toHaveCount(1);
  await customer.selectOption({ index: 1 });
  await expect(page.getByRole('combobox', { name: 'Issue from store' })).not.toHaveValue('');
  await page.getByRole('combobox', { name: 'Item 1' }).selectOption({ label: `${sku} · Valve ${sku}` });
  await page.getByRole('spinbutton', { name: 'Quantity 1' }).fill('3');
  await page.getByRole('spinbutton', { name: 'Rate 1' }).fill('500');
  await page.getByRole('button', { name: 'Save draft' }).click();
  await page.getByRole('button', { name: 'Issue invoice' }).click();
  await expect(page.getByRole('status')).toContainText('Invoice issued');
  const invoiceNo = (await page.getByRole('heading', { level: 1 }).innerText()).match(/SI-\d{5}/)![0];
  const invoiceUrl = page.url();

  // Credit note from the invoice: everything returnable is filled in; return 2.
  await page.getByRole('link', { name: 'Credit note' }).click();
  const qty = page.getByRole('spinbutton', { name: `Quantity ${sku} ${invoiceNo}` });
  await expect(qty).toHaveValue('3');
  await qty.fill('2');
  await page.getByLabel('Reason').fill('E2E: damaged in transit');
  await page.getByRole('button', { name: 'Save draft' }).click();
  await expect(page.getByRole('status')).toContainText('Draft saved');
  await page.getByRole('button', { name: 'Submit' }).click();
  await expect(page.getByRole('status')).toContainText('goods are back in stock');
  const noteNo = (await page.getByRole('heading', { level: 1 }).innerText()).match(/CN\/\d{3}\/\d{4}-\d{2}/)![0];
  const noteUrl = page.url();

  await page.getByRole('link', { name: 'Print' }).click();
  const doc = page.getByRole('article', { name: 'Credit note' });
  await expect(doc).toContainText(noteNo);
  await expect(doc).toContainText(invoiceNo);
  await expect(doc).toContainText('₹1,180.00');                                    // 2 × 500 + 18 %

  // The invoice lists it and can't be cancelled while it is live.
  await page.goto(invoiceUrl);
  await expect(page.getByRole('region', { name: 'Credit notes' })).toContainText(noteNo);
  accept(page);
  await page.getByRole('button', { name: 'Cancel invoice' }).click();
  await expect(page.getByRole('alert')).toContainText(noteNo);

  await page.goto(noteUrl);
  accept(page);
  await page.getByRole('button', { name: 'Cancel note' }).click();
  await expect(page.getByRole('status')).toContainText('Cancelled');
  await page.goto(invoiceUrl);
  accept(page);
  await page.getByRole('button', { name: 'Cancel invoice' }).click();
  await expect(page.getByRole('status')).toContainText('Cancelled');
});

test('labour work: receive customer material → return it on a labour challan → labour invoice → printed, then all cancelled', async ({ page }) => {
  const sku = `E2E-LW-${Date.now().toString().slice(-6)}`;
  const theirDc = `E2E-DC-${Date.now().toString().slice(-6)}`;
  await login(page);
  await page.goto('/master/items');
  await page.getByRole('button', { name: 'Add item' }).click();
  const itemForm = page.getByRole('form', { name: 'Add item' });
  await itemForm.getByLabel('SKU').fill(sku);
  await itemForm.getByLabel('Name').fill(`Casting ${sku}`);
  await itemForm.getByLabel('Price').fill('0');
  await itemForm.getByRole('button', { name: 'Save' }).click();
  await expect(itemForm).toBeHidden();

  // 1. Labour work order (GRN cum DC): 5 castings for ₹40 machining each.
  await page.goto('/sales/labour-work-orders/new');
  const customer = page.getByRole('combobox', { name: 'Customer' });
  await expect(customer.locator('option')).not.toHaveCount(1);
  await customer.selectOption({ index: 1 });
  await page.getByLabel('Their challan no.').fill(theirDc);
  await page.getByRole('combobox', { name: 'Item 1' }).selectOption({ label: `${sku} · Casting ${sku}` });
  await page.getByLabel('Process 1').fill('E2E machining');
  await page.getByRole('spinbutton', { name: 'Quantity 1' }).fill('5');
  await page.getByRole('spinbutton', { name: 'Labour rate 1' }).fill('40');
  await page.getByRole('button', { name: 'Save draft' }).click();
  await expect(page.getByRole('status')).toContainText('Draft saved');
  await page.getByRole('button', { name: 'Receive' }).click();
  await expect(page.getByRole('heading', { level: 1 })).toContainText('Received');
  const orderNo = (await page.getByRole('heading', { level: 1 }).innerText()).match(/LW\/\d{3}\/\d{4}-\d{2}/)![0];
  const orderUrl = page.url();

  // 2. Labour delivery challan: everything goes back.
  await page.getByRole('link', { name: 'Return material' }).click();
  await expect(page.getByRole('spinbutton', { name: `Quantity ${sku}` })).toHaveValue('5');
  await page.getByRole('button', { name: 'Save draft' }).click();
  await expect(page.getByRole('status')).toContainText('Draft saved');
  await page.getByRole('button', { name: 'Submit' }).click();
  await expect(page.getByRole('status')).toContainText('back with the customer');
  const challanUrl = page.url();

  // 3. Labour invoice: 5 × 40 = 200 + 18 % = 236.
  await page.getByRole('link', { name: 'Labour invoice' }).click();
  await expect(page.getByRole('spinbutton', { name: `Quantity ${sku}` })).toHaveValue('5');
  await expect(page.getByRole('table', { name: 'Totals' })).toContainText('₹236.00');
  await page.getByRole('button', { name: 'Save draft' }).click();
  await expect(page.getByRole('status')).toContainText('Draft saved');
  await page.getByRole('button', { name: 'Issue invoice' }).click();
  await expect(page.getByRole('status')).toContainText('Invoice issued');
  await page.getByRole('link', { name: 'Print' }).click();
  const doc = page.getByRole('article', { name: 'Labour invoice' });
  await expect(doc).toContainText('Tax Invoice (Job Work)');
  await expect(doc).toContainText(theirDc);
  await expect(doc).toContainText('₹236.00');
  await page.getByRole('link', { name: /‹ Back to LI\// }).click();

  // The order is completed; cancel invoice → challan → order.
  accept(page);
  await page.getByRole('button', { name: 'Cancel invoice' }).click();
  await expect(page.getByRole('status')).toContainText('Cancelled');
  await page.goto(challanUrl);
  accept(page);
  await page.getByRole('button', { name: 'Cancel challan' }).click();
  await expect(page.getByRole('status')).toContainText('Cancelled');
  await page.goto(orderUrl);
  await expect(page.getByRole('heading', { level: 1 })).toContainText(orderNo);
  accept(page);
  await page.getByRole('button', { name: 'Cancel order' }).click();
  await expect(page.getByRole('status')).toContainText('Cancelled');
});

test('Customer P.O. with several items, then edited: lines removed, changed, switched and added, then deleted', async ({ page }) => {
  await login(page);
  await page.goto('/sales/customer-po/new');
  const customer = page.getByRole('combobox', { name: 'Customer' });
  await expect(customer.locator('option')).not.toHaveCount(1);
  await customer.selectOption({ index: 1 });
  await page.getByLabel('Customer P.O. no.').fill(`EDIT-${Date.now()}`);
  const item = (i: number) => page.getByRole('combobox', { name: `Item ${i}` });
  // Seeded items SKU-0001 … SKU-0004, picked by their full option text.
  const label = async (n: number) => (await item(1).locator('option', { hasText: `SKU-000${n} ·` }).first().innerText()).trim();
  await expect(item(1).locator('option', { hasText: 'SKU-0001 ·' })).toBeAttached();
  for (const [i, n] of [[1, 1], [2, 2], [3, 3]]) {
    if (i > 1) await page.getByRole('button', { name: '+ Add item' }).click();
    await item(i).selectOption({ label: await label(n) });
    await page.getByRole('spinbutton', { name: `Quantity ${i}` }).fill(String(i));
  }
  await page.getByRole('button', { name: 'Save draft' }).click();
  await expect(page.getByRole('status')).toContainText('waits for authorisation');
  await expect(page.getByRole('heading', { level: 1 })).toContainText(/CPO-\d{5}/);

  // An item already on the P.O. can't be picked again.
  await expect(item(1).locator('option', { hasText: 'SKU-0002 ·' })).toBeDisabled();
  // Remove line 2; line 1 gets a new quantity and rate; line 2 (was SKU-0003) becomes SKU-0004 at that item's price.
  await page.getByRole('button', { name: 'Remove line 2' }).click();
  await page.getByRole('spinbutton', { name: 'Quantity 1' }).fill('5');
  await page.getByRole('spinbutton', { name: 'Rate 1' }).fill('123.45');
  const oldRate = await page.getByRole('spinbutton', { name: 'Rate 2' }).inputValue();
  await item(2).selectOption({ label: await label(4) });
  await expect(page.getByRole('spinbutton', { name: 'Rate 2' })).not.toHaveValue(oldRate);
  await page.getByRole('spinbutton', { name: 'Rate 2' }).fill('10');
  // The removed SKU-0002 can be added back.
  await page.getByRole('button', { name: '+ Add item' }).click();
  await item(3).selectOption({ label: await label(2) });
  await page.getByRole('spinbutton', { name: 'Rate 3' }).fill('20.5');
  await page.getByRole('spinbutton', { name: 'GST 3' }).fill('18');
  await page.getByRole('button', { name: 'Save draft' }).click();
  await expect(page.getByRole('status')).toContainText('Saved');

  // What was saved comes back: 5 × 123.45 + 3 × 10 + 20.50 + 18 % of 20.50 = 617.25 + 30 + 20.50 + 3.69 = 671.44 (seeded items: 0 % GST).
  await page.reload();
  await expect(item(1)).toHaveValue(/.+/);
  await expect(page.getByRole('combobox', { name: 'Item 4' })).toHaveCount(0);
  await expect(page.getByRole('spinbutton', { name: 'Quantity 1' })).toHaveValue('5');
  await expect(page.getByRole('spinbutton', { name: 'Rate 1' })).toHaveValue('123.45');
  await expect(item(2).locator('option:checked')).toHaveText(/^SKU-0004 ·/);
  await expect(item(3).locator('option:checked')).toHaveText(/^SKU-0002 ·/);
  await expect(page.getByRole('table', { name: 'Items' })).toContainText('₹671.44');

  accept(page);
  await page.getByRole('button', { name: 'Delete draft' }).click();
  await expect(page).toHaveURL(/\/sales\/customer-po$/);
});

test('confirmed Customer P.O. amended: on hold until the amendment is authorized, with the change on record, then cancelled', async ({ page }) => {
  await login(page);
  await page.goto('/sales/customer-po/new');
  const customer = page.getByRole('combobox', { name: 'Customer' });
  await expect(customer.locator('option')).not.toHaveCount(1);
  await customer.selectOption({ index: 1 });
  await page.getByLabel('Customer P.O. no.').fill(`AMD-${Date.now()}`);
  const item = (i: number) => page.getByRole('combobox', { name: `Item ${i}` });
  const label = async (n: number) => (await item(1).locator('option', { hasText: `SKU-000${n} ·` }).first().innerText()).trim();
  await expect(item(1).locator('option', { hasText: 'SKU-0001 ·' })).toBeAttached();
  await item(1).selectOption({ label: await label(1) });
  await page.getByRole('spinbutton', { name: 'Quantity 1' }).fill('3');
  await page.getByRole('button', { name: '+ Add item' }).click();
  await item(2).selectOption({ label: await label(2) });
  await page.getByRole('button', { name: 'Save draft' }).click();
  await expect(page.getByRole('heading', { level: 1 })).toContainText(/CPO-\d{5}/);
  const poNumber = (await page.getByRole('heading', { level: 1 }).innerText()).match(/CPO-\d{5}/)![0];
  await page.getByRole('button', { name: 'Authorize' }).click();
  await expect(page.getByRole('status')).toContainText('Authorized and confirmed');
  const poUrl = page.url();

  // Amend: line 1 to 5 at ₹99, line 2 removed, SKU-0003 added; a reason is required.
  await page.getByRole('button', { name: 'Amend' }).click();
  await expect(customer).toBeDisabled();
  await page.getByRole('spinbutton', { name: 'Quantity 1' }).fill('5');
  await page.getByRole('spinbutton', { name: 'Rate 1' }).fill('99');
  await page.getByRole('button', { name: 'Remove line 2' }).click();
  await page.getByRole('button', { name: '+ Add item' }).click();
  await item(2).selectOption({ label: await label(3) });
  await page.getByLabel('Reason for amendment').fill('Customer sent a revised P.O.');
  await page.getByRole('button', { name: 'Save amendment' }).click();
  await expect(page.getByRole('status')).toContainText('Amendment 1 saved');
  await expect(page.getByRole('heading', { level: 1 })).toContainText('Amendment 1');
  await expect(page.getByRole('link', { name: 'Produce line 1' })).toHaveCount(0);       // on hold

  // Authorized from Planning › Authorisation, listed as an amendment.
  await page.goto('/planning/authorisation');
  await page.getByRole('button', { name: `Authorize ${poNumber} Amd 1` }).click();
  await expect(page.getByRole('status')).toContainText(`${poNumber} amendment 1 authorized`);
  await page.goto(poUrl);
  await expect(page.getByRole('link', { name: 'Produce line 1' })).toBeVisible();
  const history = page.getByRole('region', { name: 'Amendments' });
  await expect(history).toContainText('Reason: Customer sent a revised P.O.');
  await expect(history).toContainText('Line 1 (SKU-0001): qty 3 → 5');
  await expect(history).toContainText('Line 2 removed: SKU-0002');
  await expect(history).toContainText('Line 3 added: SKU-0003');
  await expect(history).toContainText('Authorized by');

  accept(page);
  await page.getByRole('button', { name: 'Cancel P.O.' }).click();
  await expect(page.getByRole('status')).toContainText('Cancelled');
});
