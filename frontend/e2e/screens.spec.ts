import { expect, test, type Page } from '@playwright/test';

/** One journey per screen against the real stack (demo data). Anything a test creates, it deletes again. */
const ADMIN = { email: 'admin@demo.com', password: 'Admin@123', role: 'SuperAdmin' };
const STAFF = { email: 'staff@demo.com', password: 'Staff@1234', role: 'User' };

async function login(page: Page, who = ADMIN) {
  await page.goto('/login');
  await page.getByLabel('Email').fill(who.email);
  await page.getByLabel('Password').fill(who.password);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.locator('.user-chip .role')).toHaveText(who.role);
}

const nav = (page: Page) => page.getByRole('navigation', { name: 'Main menu' });

/** Adds a vendor, raises a PO for 4 × the first item through the menu, authorises it; returns its number. */
async function raiseAuthorizedPo(page: Page, type: 'Purchase' | 'Subcontract' = 'Purchase') {
  const vendorName = `E2E PO Vendor ${Date.now()}`;
  await page.goto('/master/vendors');
  await page.getByRole('button', { name: 'Add vendor' }).click();
  const vf = page.getByRole('form', { name: 'Add vendor' });
  await vf.getByLabel('Name', { exact: true }).fill(vendorName);
  await vf.getByLabel('State').fill('Karnataka');
  await vf.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByRole('row', { name: new RegExp(vendorName) })).toBeVisible();

  await nav(page).getByRole('button', { name: 'Purchase & Subcontract' }).click();
  await nav(page).getByRole('button', { name: 'Orders' }).click();
  await nav(page).getByRole('link', { name: 'Purchase Orders' }).click();
  await page.getByRole('link', { name: 'New purchase order' }).click();
  await page.getByRole('combobox', { name: 'Vendor' }).selectOption({ label: vendorName });
  await page.getByRole('combobox', { name: 'Order type' }).selectOption(type);
  const item = page.getByRole('combobox', { name: 'Item 1' });
  await expect(item.locator('option').nth(1)).toBeAttached();
  await item.selectOption({ index: 1 });
  await page.getByRole('spinbutton', { name: 'Quantity 1' }).fill('4');
  await page.getByRole('spinbutton', { name: 'Rate 1' }).fill('250');
  await page.getByLabel('Freight').fill('100');
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByRole('status')).toContainText('waits for authorisation');
  await expect(page.getByRole('heading', { level: 1 })).toContainText('PO/');
  const number = (await page.getByRole('heading', { level: 1 }).innerText()).match(/PO\/\d{3}\/\d{4}-\d{2}/)![0];

  await page.goto('/planning/authorisation');
  await page.getByRole('button', { name: `Authorize ${number}` }).click();
  await expect(page.getByRole('status')).toContainText(`${number} authorized.`);
  return number;
}

test.describe('screens (SuperAdmin)', () => {
  test.beforeEach(async ({ page }) => login(page));

  test('Dashboard: totals and the Sales analytics section', async ({ page }) => {
    await expect(page.locator('.stat', { hasText: 'Total orders' })).toContainText(/\d/);
    const section = page.getByRole('region', { name: 'Sales analytics' });
    await expect(section.getByRole('img', { name: /Revenue per day/ })).toBeVisible();
    await section.getByRole('link', { name: /Open full analytics/ }).click();
    await expect(page).toHaveURL(/\/analytics$/);
  });

  test('Analytics: KPIs, chart tooltip, range switch, data table', async ({ page }) => {
    // Reports > Analytics > Analytics in the side menu (the URL is still /analytics)
    await nav(page).getByRole('button', { name: 'Reports' }).click();
    await nav(page).getByRole('button', { name: 'Analytics' }).click();
    await nav(page).getByRole('link', { name: 'Analytics' }).click();
    await expect(page).toHaveURL(/\/analytics$/);
    await expect(page.getByRole('heading', { level: 1, name: 'Analytics' })).toBeVisible();
    await expect(page.getByRole('region', { name: 'Key figures' })).toContainText('Revenue');

    const chart = page.getByRole('img', { name: /Revenue per day/ });
    const box = (await chart.boundingBox())!;
    await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
    await expect(page.locator('.tooltip')).toContainText('₹');

    await page.getByRole('button', { name: '12 months' }).click();
    await expect(page.getByRole('img', { name: /Revenue per month/ })).toBeVisible();
    await page.getByText('Show data table').click();
    await expect(page.locator('.data-table tbody tr')).toHaveCount(12);
    await expect(page.getByRole('heading', { name: 'Revenue by city' })).toBeVisible();
  });

  test('Customers: seeded list is shown', async ({ page }) => {
    await page.goto('/master/customers');
    await expect(page.getByRole('table', { name: 'Customers' }).locator('tbody tr')).toHaveCount(25);
  });

  test('Vendors: add with bank details from the menu, edit, then delete', async ({ page }) => {
    const name = `E2E Vendor ${Date.now()}`;
    await nav(page).getByRole('button', { name: 'Master' }).click();
    await nav(page).getByRole('button', { name: 'Vendors' }).click();
    await nav(page).getByRole('link', { name: 'Vendors' }).click();
    await expect(page).toHaveURL(/\/master\/vendors$/);
    await expect(page.getByRole('heading', { level: 1, name: 'Vendors' })).toBeVisible();

    await page.getByRole('button', { name: 'Add vendor' }).click();
    const form = page.getByRole('form', { name: 'Add vendor' });
    await form.getByLabel('Name', { exact: true }).fill(name);
    await form.getByLabel('City').fill('Pune');
    await form.getByLabel('PAN').fill('abcde1234f');
    await form.getByLabel('Account number').fill('50100123456789');
    await form.getByLabel('IFSC').fill('hdfc0001234');
    await form.getByRole('button', { name: 'Save' }).click();

    const row = page.getByRole('row', { name: new RegExp(name) });
    await expect(row).toContainText('Pune');
    await expect(row).toContainText('30 days');

    await row.getByRole('button', { name: 'Edit' }).click();
    const edit = page.getByRole('form', { name: 'Edit vendor' });
    await expect(edit.getByLabel('PAN')).toHaveValue('ABCDE1234F'); // stored upper-case
    await expect(edit.getByLabel('IFSC')).toHaveValue('HDFC0001234');
    await edit.getByLabel('Phone').fill('020 1234 5678');
    await edit.getByRole('button', { name: 'Save' }).click();
    await expect(row).toContainText('020 1234 5678');

    page.once('dialog', (d) => d.accept());
    await row.getByRole('button', { name: 'Delete' }).click();
    await expect(page.getByRole('row', { name: new RegExp(name) })).toHaveCount(0);
  });

  test('Purchase order: raise for a new vendor, authorise in Planning › Authorisation, then cancel', async ({ page }) => {
    const number = await raiseAuthorizedPo(page);
    await page.goto('/purchase/orders');
    await page.getByRole('link', { name: number }).click();
    await expect(page.getByText(/Authorized by/)).toBeVisible();
    await expect(page.getByRole('button', { name: 'Save' })).toHaveCount(0);
    page.once('dialog', (d) => d.accept());
    await page.getByRole('button', { name: 'Cancel order' }).click();
    await expect(page.getByRole('heading', { level: 1 })).toContainText('Cancelled');
  });

  test('Goods received note: receive part of an order, submit, then short-close the order', async ({ page }) => {
    const number = await raiseAuthorizedPo(page);
    await page.goto('/purchase/orders');
    await page.getByRole('link', { name: number }).click();
    await page.getByRole('link', { name: 'Receive goods' }).click();

    const receive = page.getByRole('spinbutton', { name: /^Receive / });
    await expect(receive).toHaveValue('4');          // the pending quantity
    await receive.fill('3');
    await page.getByLabel('Vendor DC / invoice no.').fill('DC-E2E');
    await page.getByRole('button', { name: 'Save draft' }).click();
    await expect(page.getByRole('status')).toContainText('Draft saved');
    await expect(page.getByRole('heading', { level: 1 })).toContainText(/GRN\/\d{3}\/\d{4}-\d{2}/);
    await page.getByRole('button', { name: 'Submit' }).click();
    await expect(page.getByRole('status')).toContainText('recorded as received');

    await page.getByRole('link', { name: number }).click();
    const received = page.getByRole('region', { name: 'Goods received' });
    await expect(received).toContainText('3 units · vendor DC DC-E2E');
    await expect(page.getByRole('table', { name: 'Items' }).locator('tbody tr').first()).toContainText('1'); // pending 1
    page.once('dialog', (d) => d.accept());
    await page.getByRole('button', { name: 'Short close' }).click();
    await expect(page.getByRole('heading', { level: 1 })).toContainText('Short Closed');
    await expect(page.getByRole('link', { name: 'Receive goods' })).toHaveCount(0);
  });

  test('Inspection and store credit note: inspect a GRN, credit the accepted quantity to stock, then cancel', async ({ page }) => {
    const number = await raiseAuthorizedPo(page);
    await page.goto('/purchase/orders');
    await page.getByRole('link', { name: number }).click();
    await page.getByRole('link', { name: 'Receive goods' }).click();
    await expect(page.getByRole('spinbutton', { name: /^Receive / }).first()).not.toHaveValue('');   // the order's lines are in
    await page.getByRole('button', { name: 'Save draft' }).click();
    await expect(page.getByRole('status')).toContainText('Draft saved');
    await page.getByRole('button', { name: 'Submit' }).click();
    await expect(page.getByRole('status')).toContainText('recorded as received');
    const grn = (await page.getByRole('heading', { level: 1 }).innerText()).match(/GRN\/\d{3}\/\d{4}-\d{2}/)![0];

    // Inspection › Incoming: 3 of the 4 pass.
    await page.goto('/inspection/incoming');
    await page.getByRole('link', { name: grn }).click();
    const accepted = page.getByRole('spinbutton', { name: /^Accepted / });
    await expect(accepted).toHaveValue('4');
    await accepted.fill('3');
    await page.getByRole('combobox', { name: /^Reason / }).fill('Scratches');
    await page.getByRole('button', { name: 'Save inspection' }).click();
    await expect(page.getByRole('status')).toContainText('Inspection saved');

    // Store credit note: the accepted 3 go into the default store at the order rate.
    await page.getByRole('link', { name: 'Credit to store' }).click();
    await expect(page.getByRole('spinbutton', { name: /^Quantity / })).toHaveValue('3');
    await page.getByRole('button', { name: 'Save draft' }).click();
    await expect(page.getByRole('status')).toContainText('Draft saved');
    await expect(page.getByRole('heading', { level: 1 })).toContainText(/SCN\/\d{3}\/\d{4}-\d{2}/);
    await page.getByRole('button', { name: 'Submit' }).click();
    await expect(page.getByRole('status')).toContainText('in stock');
    await expect(page.getByRole('row', { name: /Total/ })).toContainText('750');

    page.once('dialog', (d) => d.accept());
    await page.getByRole('button', { name: 'Cancel note' }).click();
    await expect(page.getByRole('status')).toContainText('out of stock again');
    await page.getByRole('link', { name: grn }).click();
    await expect(page.getByRole('heading', { level: 1 })).toContainText(grn);
  });

  test('Purchase bill: book the vendor invoice for an inspected GRN, submit, then cancel', async ({ page }) => {
    const number = await raiseAuthorizedPo(page);
    await page.goto('/purchase/orders');
    await page.getByRole('link', { name: number }).click();
    await page.getByRole('link', { name: 'Receive goods' }).click();
    await expect(page.getByRole('spinbutton', { name: /^Receive / }).first()).not.toHaveValue('');   // the order's lines are in
    await page.getByRole('button', { name: 'Save draft' }).click();
    await expect(page.getByRole('status')).toContainText('Draft saved');
    await page.getByRole('button', { name: 'Submit' }).click();
    await expect(page.getByRole('status')).toContainText('recorded as received');
    const grn = (await page.getByRole('heading', { level: 1 }).innerText()).match(/GRN\/\d{3}\/\d{4}-\d{2}/)![0];
    await page.getByRole('link', { name: 'Inspect' }).click();
    await page.getByRole('button', { name: 'Save inspection' }).click();
    await expect(page.getByRole('status')).toContainText('Inspection saved');

    await page.getByRole('link', { name: grn }).click();
    await page.getByRole('link', { name: 'Make bill' }).click();
    await expect(page.getByRole('spinbutton', { name: new RegExp(`^Quantity .* ${grn.replace(/\//g, '\/')}$`) })).toHaveValue('4');
    await page.getByLabel('Vendor invoice no.').fill(`INV-E2E-${Date.now()}`);
    await page.getByRole('button', { name: 'Save draft' }).click();
    await expect(page.getByRole('status')).toContainText('Draft saved');
    await expect(page.getByRole('heading', { level: 1 })).toContainText(/PB\/\d{3}\/\d{4}-\d{2}/);
    await page.getByRole('button', { name: 'Submit' }).click();
    await expect(page.getByRole('status')).toContainText('booked');
    await expect(page.getByRole('row', { name: /Grand total/ })).toBeVisible();

    page.once('dialog', (d) => d.accept());
    await page.getByRole('button', { name: 'Cancel bill' }).click();
    await expect(page.getByRole('status')).toContainText('can be billed again');
  });

  test('Debit note: return the rejected quantity of a GRN to the vendor, submit, then cancel', async ({ page }) => {
    const number = await raiseAuthorizedPo(page);
    await page.goto('/purchase/orders');
    await page.getByRole('link', { name: number }).click();
    await page.getByRole('link', { name: 'Receive goods' }).click();
    await expect(page.getByRole('spinbutton', { name: /^Receive / }).first()).not.toHaveValue('');   // the order's lines are in
    await page.getByRole('button', { name: 'Save draft' }).click();
    await expect(page.getByRole('status')).toContainText('Draft saved');
    await page.getByRole('button', { name: 'Submit' }).click();
    await expect(page.getByRole('status')).toContainText('recorded as received');
    const grn = (await page.getByRole('heading', { level: 1 }).innerText()).match(/GRN\/\d{3}\/\d{4}-\d{2}/)![0];
    await page.getByRole('link', { name: 'Inspect' }).click();
    await page.getByRole('spinbutton', { name: /^Accepted / }).fill('3');
    await page.getByRole('combobox', { name: /^Reason / }).fill('Cracked');
    await page.getByRole('button', { name: 'Save inspection' }).click();
    await expect(page.getByRole('status')).toContainText('Inspection saved');

    await page.getByRole('link', { name: grn }).click();
    await page.getByRole('link', { name: 'Return rejected' }).click();
    await expect(page.getByRole('spinbutton', { name: /^Quantity / })).toHaveValue('1');
    await page.getByLabel('Reason', { exact: true }).fill('Rejected at incoming inspection: cracked');
    await page.getByRole('button', { name: 'Save draft' }).click();
    await expect(page.getByRole('status')).toContainText('Draft saved');
    await expect(page.getByRole('heading', { level: 1 })).toContainText(/DN\/\d{3}\/\d{4}-\d{2}/);
    await page.getByRole('button', { name: 'Submit' }).click();
    await expect(page.getByRole('status')).toContainText('vendor is debited');

    page.once('dialog', (d) => d.accept());
    await page.getByRole('button', { name: 'Cancel note' }).click();
    await expect(page.getByRole('status')).toContainText('debit is withdrawn');
  });

  test('Subcontract: send material against a subcontract order, see it at the vendor, then cancel the challan', async ({ page }) => {
    const number = await raiseAuthorizedPo(page, 'Subcontract');
    await page.goto('/purchase/orders');
    await page.getByRole('link', { name: number }).click();
    await page.getByRole('link', { name: 'Send material' }).click();
    await expect(page.getByRole('combobox', { name: 'Subcontract order' })).toHaveValue(/.+/);
    await expect(page.getByRole('combobox', { name: 'For line 1' })).not.toHaveValue('');
    const material = page.getByRole('combobox', { name: 'Material line 1' });
    // A seeded item (SKU-…, with stock), not an E2E- item another journey left at zero.
    const seeded = material.locator('option', { hasText: /^SKU-/ }).first();
    await expect(seeded).toBeAttached();
    await material.selectOption({ label: (await seeded.innerText()).trim() });
    await page.getByRole('spinbutton', { name: 'Quantity line 1' }).fill('1');
    await page.getByLabel('Vehicle no.').fill('ka 01 e2e');
    await page.getByRole('button', { name: 'Save draft' }).click();
    await expect(page.getByRole('status')).toContainText('Draft saved');
    await expect(page.getByRole('heading', { level: 1 })).toContainText(/SC\/\d{3}\/\d{4}-\d{2}/);
    const challan = (await page.getByRole('heading', { level: 1 }).innerText()).match(/SC\/\d{3}\/\d{4}-\d{2}/)![0];
    await page.getByRole('button', { name: 'Submit' }).click();
    await expect(page.getByRole('status')).toContainText('with the vendor');

    // Purchase & Subcontract › Subcontract › Subcontract Orders shows what went out.
    const purchase = nav(page).getByRole('button', { name: 'Purchase & Subcontract' });
    if ((await purchase.getAttribute('aria-expanded')) !== 'true') await purchase.click();
    await nav(page).getByRole('button', { name: 'Subcontract', exact: true }).click();
    await nav(page).getByRole('link', { name: 'Subcontract Orders' }).click();
    await page.getByRole('link', { name: number }).click();
    await expect(page.getByRole('link', { name: challan })).toBeVisible();
    await page.getByRole('link', { name: challan }).click();

    page.once('dialog', (d) => d.accept());
    await page.getByRole('button', { name: 'Cancel challan' }).click();
    await expect(page.getByRole('status')).toContainText('back in stock');
  });

  test('Items: seeded list with prices; the old Products link still works', async ({ page }) => {
    await page.goto('/master/products');
    await expect(page).toHaveURL(/\/master\/items$/);
    await expect(page.getByRole('table', { name: 'Items' })).toContainText('₹');
  });

  test('Categories and HSN / SAC codes: an item picks both, a rename follows to the item, then all deleted', async ({ page }) => {
    const stamp = Date.now().toString();
    const category = `E2E Category ${stamp}`;
    const code = `7${stamp.slice(-7)}`;
    const sku = `E2E-IM-${stamp.slice(-6)}`;
    await page.goto('/master/categories');
    await page.getByRole('button', { name: 'Add category' }).click();
    await page.getByRole('form', { name: 'Add category' }).getByLabel('Name').fill(category);
    await page.getByRole('button', { name: 'Save' }).click();
    await expect(page.getByRole('row', { name: new RegExp(category) })).toBeVisible();

    await expect(nav(page).getByRole('link', { name: 'HSN / SAC Codes' })).toBeVisible();
    await nav(page).getByRole('link', { name: 'HSN / SAC Codes' }).click();
    await page.getByRole('button', { name: 'Add code' }).click();
    const hf = page.getByRole('form', { name: 'Add code' });
    await hf.getByLabel('Code').fill(code);
    await hf.getByLabel('GST %').fill('12');
    await hf.getByRole('button', { name: 'Save' }).click();
    await expect(page.getByRole('row', { name: new RegExp(code) })).toContainText('HSN');

    // The item takes the category and the code; the code brings GST 12 %.
    await page.goto('/master/items');
    await page.getByRole('button', { name: 'Add item' }).click();
    const itemForm = page.getByRole('form', { name: 'Add item' });
    await itemForm.getByLabel('SKU').fill(sku);
    await itemForm.getByLabel('Name').fill(`Bracket ${sku}`);
    await itemForm.getByLabel('Price').fill('10');
    await itemForm.getByLabel('Category').fill(category);
    await expect(itemForm.locator(`#hsn-code-list option[value="${code}"]`)).toBeAttached();
    await itemForm.getByLabel('HSN / SAC code').fill(code);
    await expect(itemForm.getByLabel('GST %')).toHaveValue('12');
    await itemForm.getByRole('button', { name: 'Save' }).click();
    await expect(itemForm).toBeHidden();

    // Renaming the category renames it on the item.
    await page.goto('/master/categories');
    const catRow = page.getByRole('row', { name: new RegExp(category) });
    await expect(catRow).toContainText('1');
    await catRow.getByRole('button', { name: 'Edit' }).click();
    await page.getByRole('form', { name: 'Edit category' }).getByLabel('Name').fill(`${category} R`);
    await page.getByRole('button', { name: 'Save' }).click();
    await expect(page.getByRole('row', { name: new RegExp(`${category} R`) })).toBeVisible();
    await page.goto('/master/items');
    await page.getByRole('searchbox', { name: 'Search' }).fill(sku);
    const itemRow = page.getByRole('row', { name: new RegExp(sku) });
    await expect(itemRow).toContainText(`${category} R`);
    await expect(itemRow).toContainText(code);

    // Clean up: the item, then the (now unused) category and code.
    page.once('dialog', (d) => d.accept());
    await itemRow.getByRole('button', { name: 'Delete' }).click();
    await expect(page.getByRole('row', { name: new RegExp(sku) })).toHaveCount(0);
    await page.goto('/master/categories');
    page.once('dialog', (d) => d.accept());
    await page.getByRole('row', { name: new RegExp(`${category} R`) }).getByRole('button', { name: 'Delete' }).click();
    await expect(page.getByRole('row', { name: new RegExp(category) })).toHaveCount(0);
    await page.goto('/master/hsn-codes');
    page.once('dialog', (d) => d.accept());
    await page.getByRole('row', { name: new RegExp(code) }).getByRole('button', { name: 'Delete' }).click();
    await expect(page.getByRole('row', { name: new RegExp(code) })).toHaveCount(0);
  });

  test('Engineering: material and process, a BOM activated then revised, a work order fills from it, then obsolete', async ({ page }) => {
    const stamp = Date.now().toString().slice(-6);
    const grade = `E2E${stamp}`;
    const proc = `P${stamp}`;
    // Masters: a material grade and a process.
    await page.goto('/master/materials');
    await page.getByRole('button', { name: 'Add material' }).click();
    const mf = page.getByRole('form', { name: 'Add material' });
    await mf.getByLabel('Grade').fill(grade.toLowerCase());
    await mf.getByLabel('Name', { exact: true }).fill('E2E steel');
    await mf.getByLabel('Density (g/cm³)').fill('7.85');
    await mf.getByRole('button', { name: 'Save' }).click();
    await expect(page.getByRole('row', { name: new RegExp(grade) })).toContainText('7.85');
    await page.goto('/master/processes');
    await page.getByRole('button', { name: 'Add process' }).click();
    const pf = page.getByRole('form', { name: 'Add process' });
    await pf.getByLabel('Code').fill(proc);
    await pf.getByLabel('Name', { exact: true }).fill('E2E cutting');
    await pf.getByLabel('Rate / hour (₹)').fill('600');
    await pf.getByRole('button', { name: 'Save' }).click();
    await expect(page.getByRole('row', { name: new RegExp(proc) })).toContainText('₹600');

    // Items: a finished bracket and a raw plate (₹50 standard cost) of that grade.
    await page.goto('/master/items');
    for (const [sku, type, cost] of [[`E2E-BR-${stamp}`, 'Finished Good', '0'], [`E2E-PL-${stamp}`, 'Raw Material', '50']]) {
      await page.getByRole('button', { name: 'Add item' }).click();
      const f = page.getByRole('form', { name: 'Add item' });
      await f.getByLabel('SKU').fill(sku);
      await f.getByLabel('Name').fill(`${type} ${sku}`);
      await f.getByRole('combobox', { name: 'Item type' }).selectOption(type);
      await f.getByLabel('Price').fill('100');
      await f.getByLabel('Standard cost').fill(cost);
      if (type === 'Raw Material') await f.getByRole('combobox', { name: 'Material' }).selectOption({ label: `${grade} · E2E steel` });
      await f.getByRole('button', { name: 'Save' }).click();
      await expect(f).toBeHidden();
    }

    // BOM: 0.5 plate + 10 % scrap = ₹27.50; cutting 30 min set-up + 5 min = ₹350.
    await page.goto('/production/bom');
    await page.getByRole('link', { name: 'New BOM' }).click();
    const parent = page.getByRole('combobox', { name: 'Item' });
    await expect(parent.locator('option', { hasText: `E2E-BR-${stamp}` })).toBeAttached();
    await parent.selectOption({ label: `E2E-BR-${stamp} · Finished Good E2E-BR-${stamp}` });
    await page.getByRole('combobox', { name: 'Component 1' }).selectOption({ label: `E2E-PL-${stamp} · Raw Material E2E-PL-${stamp}` });
    await page.getByRole('spinbutton', { name: 'Quantity 1' }).fill('0.5');
    await page.getByRole('spinbutton', { name: 'Scrap % 1' }).fill('10');
    await page.getByRole('button', { name: '+ Add step' }).click();
    await page.getByRole('combobox', { name: 'Process 1' }).selectOption({ label: `${proc} · E2E cutting` });
    await page.getByRole('spinbutton', { name: 'Set-up minutes 1' }).fill('30');
    await page.getByRole('spinbutton', { name: 'Cycle minutes 1' }).fill('5');
    await expect(page.getByRole('region', { name: 'Estimated cost' })).toContainText('₹377.50');
    await page.getByRole('button', { name: 'Save draft' }).click();
    await expect(page.getByRole('status')).toContainText('Draft saved');
    await page.getByRole('button', { name: 'Activate' }).click();
    await expect(page.getByRole('status')).toContainText('Activated');
    await expect(page.getByRole('heading', { level: 1 })).toContainText('rev. 1');

    // A work order for 3 brackets takes 0.5 × 1.1 × 3 = 1.65 → 2 plates.
    await page.goto('/production/work-orders/new');
    const toMake = page.getByRole('combobox', { name: 'Item to produce' });
    await expect(toMake.locator('option', { hasText: `E2E-BR-${stamp}` })).toBeAttached();
    await toMake.selectOption({ label: `E2E-BR-${stamp} · Finished Good E2E-BR-${stamp}` });
    await page.getByRole('spinbutton', { name: 'Quantity', exact: true }).fill('3');
    await page.getByRole('button', { name: 'Fill from BOM' }).click();
    await expect(page.getByRole('status')).toContainText('Materials filled');
    await expect(page.getByRole('spinbutton', { name: 'Material quantity 1' })).toHaveValue('2');

    // Revision 2 is a draft copy; deleting it leaves revision 1 active, which is then made obsolete.
    await page.goto('/production/bom');
    await page.getByRole('searchbox', { name: 'Search' }).fill(`E2E-BR-${stamp}`);
    await page.getByRole('link', { name: new RegExp(`E2E-BR-${stamp}`) }).click();
    await page.getByRole('button', { name: 'New revision' }).click();
    await expect(page.getByRole('heading', { level: 1 })).toContainText('rev. 2');
    page.once('dialog', (d) => d.accept());
    await page.getByRole('button', { name: 'Delete draft' }).click();
    await expect(page).toHaveURL(/\/production\/bom$/);
    await page.getByRole('searchbox', { name: 'Search' }).fill(`E2E-BR-${stamp}`);
    await page.getByRole('link', { name: new RegExp(`E2E-BR-${stamp}`) }).click();
    page.once('dialog', (d) => d.accept());
    await page.getByRole('button', { name: 'Make obsolete' }).click();
    await expect(page.getByRole('status')).toContainText('obsolete');
  });

  test('General masters: a machine, a rejection reason and a payment term offered on a quotation; a state is normalized', async ({ page }) => {
    const stamp = Date.now().toString().slice(-6);
    const remove = async (text: string) => {
      page.once('dialog', (d) => d.accept());
      await page.getByRole('row', { name: new RegExp(text) }).getByRole('button', { name: 'Delete' }).click();
      await expect(page.getByRole('row', { name: new RegExp(text) })).toHaveCount(0);
    };
    await page.goto('/maintenance/machines');
    await page.getByRole('button', { name: 'Add machine' }).click();
    await page.getByLabel('Machine no.').fill(`e2e-${stamp}`);
    await page.getByLabel('Name', { exact: true }).fill('E2E lathe');
    await page.getByRole('button', { name: 'Save' }).click();
    await expect(page.getByRole('row', { name: new RegExp(`E2E-${stamp}`) })).toContainText('E2E lathe');
    await remove(`E2E-${stamp}`);

    await page.goto('/master/rejection-reasons');
    await page.getByRole('button', { name: 'Add reason' }).click();
    await page.getByRole('textbox', { name: 'Reason' }).fill(`E2E reason ${stamp}`);
    await page.getByRole('button', { name: 'Save' }).click();
    await expect(page.getByRole('row', { name: new RegExp(`E2E reason ${stamp}`) })).toBeVisible();
    await remove(`E2E reason ${stamp}`);

    await page.goto('/master/terms');
    await page.getByRole('button', { name: 'Add term' }).click();
    await page.getByRole('textbox', { name: 'Term' }).fill(`E2E term ${stamp}`);
    await page.getByRole('button', { name: 'Save' }).click();
    await expect(page.getByRole('row', { name: new RegExp(`E2E term ${stamp}`) })).toBeVisible();
    await page.goto('/sales/quotations/new');
    await expect(page.locator(`#payment-terms-list option[value="E2E term ${stamp}"]`)).toBeAttached();
    await page.goto('/master/terms');
    await remove(`E2E term ${stamp}`);

    await page.goto('/master/customers');
    await page.getByRole('button', { name: 'Add customer' }).click();
    const f = page.getByRole('form', { name: 'Add customer' });
    await f.getByLabel('Name', { exact: true }).fill(`E2E State ${stamp}`);
    await f.getByLabel('State').fill('mh');
    await f.getByRole('button', { name: 'Save' }).click();
    await page.getByRole('searchbox', { name: 'Search' }).fill(`E2E State ${stamp}`);
    await expect(page.getByRole('row', { name: new RegExp(`E2E State ${stamp}`) })).toContainText('Maharashtra');
    await remove(`E2E State ${stamp}`);
  });

  test('Units of measure: add a unit, rename it, then delete it', async ({ page }) => {
    const code = `U${Date.now().toString().slice(-6)}`;
    const row = () => page.getByRole('table', { name: 'Units of measure' }).getByRole('row', { name: new RegExp(code, 'i') });
    await page.goto('/master/uom');
    await expect(page.getByRole('heading', { name: 'Units of measure' })).toBeVisible();
    await page.getByRole('button', { name: 'Add unit' }).click();
    const add = page.getByRole('form', { name: 'Add unit' });
    await add.getByLabel('Code').fill(code);
    await add.getByLabel('Name').fill('E2E unit');
    await add.getByRole('button', { name: 'Save' }).click();
    await expect(row()).toContainText('E2E unit');

    await row().getByRole('button', { name: 'Edit' }).click();
    const edit = page.getByRole('form', { name: 'Edit unit' });
    await edit.getByLabel('Name').fill('E2E unit renamed');
    await edit.getByRole('button', { name: 'Save' }).click();
    await expect(row()).toContainText('E2E unit renamed');

    page.once('dialog', (d) => d.accept());
    await row().getByRole('button', { name: 'Delete' }).click();
    await expect(row()).toHaveCount(0);
  });

  test('Sales Orders: latest orders', async ({ page }) => {
    await nav(page).getByRole('button', { name: 'Sales & Labour Work' }).click();
    await nav(page).getByRole('button', { name: 'Orders' }).click();
    await nav(page).getByRole('link', { name: 'Sales Orders' }).click();
    await expect(page.getByRole('table', { name: 'Orders' }).locator('tbody tr')).toHaveCount(25);
  });

  test('Users: create a user, then delete it', async ({ page }) => {
    const email = `e2e-${Date.now()}@demo.com`;
    await page.goto('/master/users');
    const form = page.getByRole('form', { name: 'Create user' });
    await form.getByLabel('Full name').fill('E2E Temp');
    await form.getByLabel('Email').fill(email);
    await form.getByLabel('Password').fill('Passw0rd!');
    await form.getByRole('button', { name: 'Create user' }).click();
    const row = page.getByRole('row', { name: new RegExp(email) });
    await expect(row).toBeVisible();

    page.once('dialog', (d) => d.accept());
    await row.getByRole('button', { name: 'Delete' }).click();
    await expect(row).toHaveCount(0);
  });

  test('User Rights: pick a user and see their matrix', async ({ page }) => {
    await page.goto('/master/user-rights');
    const picker = page.getByRole('combobox', { name: 'User' });
    const staff = picker.locator('option', { hasText: '(User)' }).first();
    await picker.selectOption((await staff.getAttribute('value'))!);
    await expect(page).toHaveURL(/user=/);
    await expect(page.getByRole('checkbox').first()).toBeVisible();
  });

  test('Role Rights: User role defaults are listed', async ({ page }) => {
    await page.goto('/master/role-rights');
    await expect(page.getByRole('combobox', { name: 'Role' })).toHaveValue('2');
    await expect(page.getByRole('row', { name: /Customers/ }).first()).toBeVisible();
  });

  test('Pages master (Settings › Pages): Analytics is listed as Ready; not in the side menu', async ({ page }) => {
    await expect(nav(page).getByRole('link', { name: 'Pages' })).toHaveCount(0);
    await page.goto('/master/pages'); // old URL redirects to the Settings tab
    await expect(page).toHaveURL(/\/settings\/pages$/);
    await expect(page.getByRole('row', { name: /analytics/ })).toContainText('Ready');
  });

  test('legacy V.SMART URL redirects', async ({ page }) => {
    await page.goto('/customer');
    await expect(page).toHaveURL(/\/master\/customers$/);
  });

  test('Settings: profile, two-factor setup (cancelled) and the Users tab', async ({ page }) => {
    await page.getByRole('link', { name: 'Settings' }).click();
    await expect(page.getByRole('heading', { level: 1, name: 'Settings' })).toBeVisible();
    await expect(page.getByLabel('Email')).toHaveValue(ADMIN.email);

    // Start the setup to see the QR code, then cancel: 2FA stays off, so other journeys can still sign in
    await page.getByRole('navigation', { name: 'Settings sections' }).getByRole('link', { name: 'Two-factor sign-in' }).click();
    await page.getByRole('button', { name: /set up two-factor/i }).click();
    await expect(page.getByRole('img', { name: /qr code/i })).toBeVisible();
    await expect(page.getByLabel('Setup key')).not.toBeEmpty();
    await page.getByRole('button', { name: 'Cancel' }).click();
    await expect(page.getByRole('button', { name: /set up two-factor/i })).toBeVisible();

    // SuperAdmin edits everyone below: the demo Admin, Manager and User are listed, the owner is not
    await page.getByRole('navigation', { name: 'Settings sections' }).getByRole('link', { name: 'Users' }).click();
    const table = page.getByRole('table', { name: 'Editable users' });
    await expect(table.getByText('manager@demo.com')).toBeVisible();
    await expect(table.getByText('staff@demo.com')).toBeVisible();
    await expect(table.getByText(ADMIN.email)).toHaveCount(0);
  });
});

test.describe('screens (User role)', () => {
  test.beforeEach(async ({ page }) => login(page, STAFF));

  test('no Analytics in menu or on the Dashboard, and the URL is blocked', async ({ page }) => {
    await expect(page.getByRole('heading', { level: 1, name: 'Dashboard' })).toBeVisible();
    await expect(nav(page).getByRole('link', { name: 'Analytics' })).toHaveCount(0);
    await expect(page.getByRole('region', { name: 'Sales analytics' })).toHaveCount(0);
    await page.goto('/analytics');
    await expect(page.getByRole('heading', { name: 'No access' })).toBeVisible();
  });

  test('can read Customers but sees no Delete button', async ({ page }) => {
    await page.goto('/master/customers');
    await expect(page.getByRole('table', { name: 'Customers' }).locator('tbody tr').first()).toBeVisible();
    await expect(page.getByRole('button', { name: 'Delete' })).toHaveCount(0);
  });

  test('Master screens are blocked', async ({ page }) => {
    await page.goto('/master/users');
    await expect(page.getByRole('heading', { name: 'No access' })).toBeVisible();
    await page.goto('/master/vendors'); // vendors carry bank details: no rights by default
    await expect(page.getByRole('heading', { name: 'No access' })).toBeVisible();
    for (const url of ['/purchase/orders', '/purchase/grn', '/planning/authorisation', '/inspection/incoming', '/purchase/store-credit-notes',
      '/purchase/bills', '/purchase/debit-notes', '/purchase/subcontract-orders', '/purchase/subcontract-challans']) {
      await page.goto(url);
      await expect(page.getByRole('heading', { name: 'No access' })).toBeVisible();
    }
  });

  test('Settings: own account only, no Users tab', async ({ page }) => {
    await page.goto('/settings/users');
    await expect(page.getByRole('form', { name: 'Profile' })).toBeVisible(); // sent back to Profile
    const tabs = page.getByRole('navigation', { name: 'Settings sections' });
    await expect(tabs.getByRole('link', { name: 'Two-factor sign-in' })).toBeVisible();
    await expect(tabs.getByRole('link', { name: 'Users' })).toHaveCount(0);
  });
});

test.describe('Messages (end-to-end encrypted)', () => {
  const PASSPHRASE = 'e2e secure chat passphrase';

  /** Opens Messages and gets past the key gate whatever state an earlier run left the demo user in. */
  async function openMessages(page: Page) {
    await nav(page).getByRole('link', { name: 'Messages' }).click();
    const setup = page.getByRole('heading', { name: 'Set up secure messaging' });
    const unlock = page.getByRole('heading', { name: 'Unlock your messages' });
    await expect(setup.or(unlock)).toBeVisible();
    if (await setup.isVisible()) {
      await page.getByLabel('New passphrase').fill(PASSPHRASE);
      await page.getByLabel('Repeat passphrase').fill(PASSPHRASE);
      await page.getByRole('button', { name: 'Set up' }).click();
    } else {
      await page.getByLabel('Passphrase').fill(PASSPHRASE);
      await page.getByRole('button', { name: 'Unlock' }).click();
      if (await page.getByText('That passphrase is not correct.').isVisible({ timeout: 3000 }).catch(() => false)) {
        await page.getByRole('button', { name: 'Forgot your passphrase?' }).click();
        await page.getByLabel('New passphrase').fill(PASSPHRASE);
        await page.getByLabel('Repeat passphrase').fill(PASSPHRASE);
        await page.getByRole('button', { name: 'Reset key' }).click();
      }
    }
    await expect(page.getByRole('complementary', { name: 'Conversations' })).toBeVisible();
  }

  test('the SuperAdmin announces, a member decrypts it but cannot reply there or start a chat with senior roles', async ({ browser }) => {
    const staff = await (await browser.newContext()).newPage();
    await login(staff, STAFF);
    await openMessages(staff); // the member's key must exist before the announcement is encrypted for it

    const owner = await (await browser.newContext()).newPage();
    await login(owner);
    await openMessages(owner);
    await expect(owner.getByRole('button', { name: 'New' })).toBeVisible(); // the owner can start chats too
    await owner.getByRole('button', { name: /Announcements/ }).click();
    const text = `Plant closed on Friday (${Date.now()})`;
    await owner.getByLabel('Message').fill(text);
    await owner.getByRole('button', { name: 'Send' }).click();
    await expect(owner.getByTestId('chat-message').filter({ hasText: text })).toBeVisible();

    await staff.getByRole('button', { name: /Announcements/ }).click();
    await expect(staff.getByTestId('chat-message').filter({ hasText: text })).toBeVisible();
    await expect(staff.getByText('Only the organization owner can post here.')).toBeVisible();
    await expect(staff.getByLabel('Message')).toHaveCount(0);

    // A User has no "Message Senior Roles" right by default: more senior people aren't contacts
    await staff.getByRole('button', { name: 'New' }).click();
    await expect(staff.getByText(/listed only if you have the Message Senior Roles right/)).toBeVisible();
    for (const senior of [/Demo Admin/, /Demo Manager/, /Demo Team Lead/])
      await expect(staff.getByRole('checkbox', { name: senior })).toHaveCount(0);
  });

  test('everyone in the organization posts in the General channel', async ({ browser }) => {
    const staff = await (await browser.newContext()).newPage();
    await login(staff, STAFF);
    await openMessages(staff);

    const owner = await (await browser.newContext()).newPage();
    await login(owner);
    await openMessages(owner);
    await owner.getByRole('button', { name: /General/ }).click();
    const hello = `Good morning everyone (${Date.now()})`;
    await owner.getByLabel('Message').fill(hello);
    await owner.getByRole('button', { name: 'Send' }).click();
    await expect(owner.getByTestId('chat-message').filter({ hasText: hello })).toBeVisible();

    await staff.getByRole('button', { name: /General/ }).click();
    await expect(staff.getByTestId('chat-message').filter({ hasText: hello })).toBeVisible();
    const reply = `Morning! (${Date.now()})`;
    await staff.getByLabel('Message').fill(reply);
    await staff.getByRole('button', { name: 'Send' }).click();
    await expect(owner.getByTestId('chat-message').filter({ hasText: reply })).toBeVisible();
  });
});
