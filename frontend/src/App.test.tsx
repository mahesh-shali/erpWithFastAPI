import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import App from './App';
import { USER_KEY } from './api/client';
import { calls, jsonResponse, mockApi, perm, renderWithProviders, signIn, type Route } from './test/utils';

/** Every screen's data endpoint answers with empty data; only routing and guards are under test. */
/** A server-rendered print (Customer P.O. / Work Order) for the print routes. */
const printed = (pageKey: string, documentId: string, number: string) => ({
  pageKey, documentId, number, title: number, formats: [],
  template: { templateId: null, name: 'Built-in layout', version: 0, html: `<div class="print-root">${number}</div>`, css: '' },
});

const EMPTY: Route[] = [
  ['GET', '/api/dashboard/stats', { customers: 1, products: 2, orders: 3, revenue: 4, lowStockProducts: 0 }],
  ['GET', '/api/analytics*', jsonResponse({ title: 'not needed' }, 500)],
  ['GET', '/api/customers*', { items: [], page: 1, pageSize: 25, total: 0 }],
  ['GET', '/api/products*', { items: [], page: 1, pageSize: 25, total: 0 }],
  ['GET', '/api/orders*', []],
  ['GET', '/api/users', []],
  ['GET', '/api/roles/assignable', []],
  ['GET', '/api/roles', []],
  ['GET', '/api/master/pages', []],
  ['GET', '/api/master-upload', []],
  ['POST', '/api/auth/logout', undefined],
  ['GET', '/api/uoms*', []],
  ['GET', '/api/stores*', []],
  // Paged reports need the paged shape: a bare [] crashed the screen whenever the reply landed before the test ended.
  ['GET', '/api/stock/position*', { items: [], page: 1, pageSize: 50, total: 0, totalQuantity: 0, totalValue: 0 }],
  ['GET', '/api/stock/ledger*', { items: [], page: 1, pageSize: 50, total: 0 }],
  ['GET', '/api/stock/details*', { items: [], page: 1, pageSize: 50, total: 0 }],
  ['GET', '/api/stock/*', []],
  ['GET', '/api/bank-accounts/lookup', { canRecord: true, accounts: [{ id: 'ba1', name: 'Main bank', accountType: 'Bank', openingDate: '2026-11-01', isActive: true }] }],
  ['GET', '/api/bank-accounts', { canRecord: true, accounts: [] }],
  ['GET', '/api/bank-transactions?*', { accountId: 'ba1', account: 'Main bank', from: '2026-12-01', to: '2026-12-17', opening: 0, moneyIn: 0, moneyOut: 0, closing: 0, bookBalance: 0, bankBalance: 0, notCleared: 0, rows: [] }],
  ['GET', '/api/receipts/open', []],
  ['GET', '/api/receipts*', { items: [], page: 1, pageSize: 25, total: 0 }],
  ['GET', '/api/payments/open', []],
  ['GET', '/api/payments*', { items: [], page: 1, pageSize: 25, total: 0 }],
  ['GET', '/api/expense-bills*', { items: [], page: 1, pageSize: 25, total: 0 }],
  ['GET', '/api/gstr1?*', { month: '2026-11', gstin: null, company: 'Demo Corp', sections: [], total: {}, documents: [], hsn: [], series: [], problems: [], canDownload: false }],
  ['GET', '/api/journal-vouchers/ledgers', { ledgers: [], groups: [] }],
  ['GET', '/api/journal-vouchers*', { items: [], page: 1, pageSize: 25, total: 0 }],
  ['GET', '/api/financial-statements/profit-and-loss?*', { from: '2026-04-01', to: '2026-12-17', income: [], costs: [], grossProfit: 0, otherIncome: [], expenses: [], netProfit: 0, notes: [] }],
  ['GET', '/api/financial-statements/balance-sheet?*', { date: '2026-12-17', liabilities: [], assets: [], totalLiabilities: 0, totalAssets: 0, notes: [] }],
  ['GET', '/api/ledger?*', { from: '2026-04-01', to: '2026-12-17', rows: [], openingDebit: 0, openingCredit: 0, debit: 0, credit: 0, closingDebit: 0, closingCredit: 0 }],
  ['GET', '/api/tally?*', { from: '2026-11-01', to: '2026-11-30', types: [], ledgers: [], vouchers: [], problems: [], canDownload: false }],
  // Print screens (before the list mocks, which share the prefix)
  ['GET', '/api/customer-pos/p1/print*', printed('customer-pos', 'p1', 'CPO-00001')],
  ['GET', '/api/work-orders/w1/print*', printed('work-orders', 'w1', 'WO-00001')],
  ['GET', '/api/customer-pos*', { items: [], page: 1, pageSize: 25, total: 0 }],
  ['GET', '/api/work-orders*', { items: [], page: 1, pageSize: 25, total: 0 }],
  ['GET', '/api/sales-invoices*', { items: [], page: 1, pageSize: 25, total: 0 }],
  ['GET', '/api/sales/lookups/*', []],
  ['GET', '/api/purchase-orders*', { items: [], page: 1, pageSize: 25, total: 0 }],
  ['GET', '/api/purchase/lookups/*', []],
  ['GET', '/api/approvals/*', []],
  ['GET', '/api/goods-receipts*', { items: [], page: 1, pageSize: 25, total: 0 }],
  ['GET', '/api/incoming-inspections*', { items: [], page: 1, pageSize: 25, total: 0 }],
  ['GET', '/api/store-credit-notes/open-receipts', []],
  ['GET', '/api/store-credit-notes*', { items: [], page: 1, pageSize: 25, total: 0 }],
  ['GET', '/api/purchase-bills*', { items: [], page: 1, pageSize: 25, total: 0 }],
  ['GET', '/api/debit-notes*', { items: [], page: 1, pageSize: 25, total: 0 }],
  ['GET', '/api/subcontract-orders*', { items: [], page: 1, pageSize: 25, total: 0 }],
  ['GET', '/api/quotations*', { items: [], page: 1, pageSize: 25, total: 0 }],
  ['GET', '/api/leads*', { items: [], page: 1, pageSize: 25, total: 0 }],
  ['GET', '/api/proforma-invoices/pi1', {
    id: 'pi1', number: 'PI/001/2026-27', status: 'Draft', proformaDate: '2026-12-02', validUntil: null, isExpired: false, customerPoId: 'p1',
    customerPoNumber: 'CPO-00001', customerPoNo: 'X/1', customerId: 'c1', customerName: 'Acme', billingName: 'Acme', billingAddress: null,
    billingTaxId: null, billingState: null, paymentTerms: null, remarks: null, subTotal: 0, taxTotal: 0, roundOff: 0, grandTotal: 0,
    advancePercent: 0, advanceAmount: 0, isInterState: false, amountInWords: 'Rupees Zero Only', taxSummary: [],
    company: { name: 'Demo Corp', address: null, state: null, phone: null, email: null, taxId: null }, createdBy: null, createdAt: '',
    submittedAt: null, cancelledAt: null, lines: [],
  }],
  ['GET', '/api/proforma-invoices*', { items: [], page: 1, pageSize: 25, total: 0 }],
  ['GET', '/api/credit-notes/cn1', {
    id: 'cn1', number: 'CN/001/2026-27', kind: 'Rate Difference', status: 'Draft', customerId: 'c1', customerName: 'Acme', customerState: null,
    customerTaxId: null, noteDate: '2026-12-02', storeId: null, store: null, reason: 'Price revised', remarks: null, subTotal: 0, taxTotal: 0,
    roundOff: 0, grandTotal: 0, isInterState: false, amountInWords: 'Rupees Zero Only', createdBy: null, createdAt: '', submittedAt: null,
    cancelledAt: null, lines: [],
  }],
  ['GET', '/api/credit-notes*', { items: [], page: 1, pageSize: 25, total: 0 }],
  ['GET', '/api/labour-invoices/li1', {
    id: 'li1', number: 'LI/001/2026-27', status: 'Draft', labourChallanId: 'lc1', labourChallanNumber: 'LDC/001/2026-27', labourWorkOrderId: 'lw1',
    labourWorkOrderNumber: 'LW/001/2026-27', customerDcNo: 'X/1', customerId: 'c1', customerName: 'Acme', invoiceDate: '2026-12-02',
    dueDate: '2026-12-02', billingName: 'Acme', billingAddress: null, billingTaxId: null, billingState: null, remarks: null, subTotal: 0,
    taxTotal: 0, roundOff: 0, grandTotal: 0, interState: false, amountInWords: 'Rupees Zero Only', taxSummary: [],
    company: { name: 'Maker Ltd', address: null, state: null, phone: null, email: null, taxId: null }, createdBy: null, createdAt: '',
    submittedAt: null, cancelledAt: null, lines: [],
  }],
  ['GET', '/api/labour-work-orders*', { items: [], page: 1, pageSize: 25, total: 0 }],
  ['GET', '/api/labour-challans*', { items: [], page: 1, pageSize: 25, total: 0 }],
  ['GET', '/api/labour-invoices*', { items: [], page: 1, pageSize: 25, total: 0 }],
  ['GET', '/api/company', { name: 'Maker Ltd', address: null, state: null, phone: null, email: null, taxId: null }],
  ['GET', '/api/enquiries*', { items: [], page: 1, pageSize: 25, total: 0 }],
  ['GET', '/api/checklists*', []],
  ['GET', '/api/currencies*', []],
  ['GET', '/api/sessions*', { items: [], page: 1, pageSize: 25, total: 0 }],
  ['GET', '/api/item-categories*', []],
  ['GET', '/api/hsn-codes*', []],
  ['GET', '/api/materials*', []],
  ['GET', '/api/processes*', []],
  ['GET', '/api/machines*', []],
  ['GET', '/api/terms*', []],
  ['GET', '/api/rejection-reasons*', []],
  ['GET', '/api/boms*', { items: [], page: 1, pageSize: 25, total: 0 }],
  ['GET', '/api/subcontract-challans*', { items: [], page: 1, pageSize: 25, total: 0 }],
  ['GET', '/api/delivery-challans*', { items: [], page: 1, pageSize: 25, total: 0 }],
  ['GET', '/api/purchase/lookups/vendors', []],
  ['GET', '/api/account', { id: 'u1', email: 'admin@demo.com', fullName: 'Demo Admin', role: 'SuperAdmin', twoFactorEnabled: false, recoveryCodesLeft: 0 }],
  ['GET', '/api/print-templates/setup*', { isPlatformAdmin: false, currentOrganizationId: 'o1', organizations: [{ id: 'o1', name: 'Demo Corp' }], modules: [] }],
  ['GET', '/api/print-templates*', []],
  ['GET', '/api/stock-entries*', { items: [], page: 1, pageSize: 25, total: 0 }],
  ['GET', '/api/chat/keys/me', undefined],
];

const ALL_PAGES = [
  perm('dashboard', 'VR', { name: 'Dashboard', route: '/' }),
  perm('analytics', 'VR', { name: 'Analytics', route: '/analytics' }),
  perm('ai-chat', 'VR', { name: 'AI Assistant', route: '/assistant' }),
  perm('messages', 'VRW', { name: 'Messages', route: '/messages' }),
  perm('customers', 'VR', { name: 'Customers', route: '/master/customers' }),
  perm('vendors', 'VR', { name: 'Vendors', route: '/master/vendors' }),
  perm('purchase-orders', 'VRW', { name: 'Purchase Orders', route: '/purchase/orders' }),
  perm('authorisation', 'VRU', { name: 'Authorisation', route: '/planning/authorisation' }),
  perm('products', 'VR', { name: 'Items', route: '/master/items' }),
  perm('customer-pos', 'VRW', { name: 'Customer P.O.', route: '/sales/customer-po' }),
  perm('work-orders', 'VRW', { name: 'Work Orders', route: '/production/work-orders' }),
  perm('sales-invoices', 'VRW', { name: 'Sales Invoices', route: '/sales/invoices' }),
  perm('stock-details', 'VR', { name: 'Stock Details', route: '/inventory/stock-details' }),
  perm('orders', 'VR', { name: 'Sales Orders', route: '/sales/orders' }),
  perm('master-users', 'VR', { name: 'Users', route: '/master/users' }),
  perm('master-user-rights', 'VR', { name: 'User Rights', route: '/master/user-rights' }),
  perm('sessions', 'VRD', { name: 'Active Sessions', route: '/master/sessions' }),
  perm('master-role-rights', 'VR', { name: 'Role Rights', route: '/master/role-rights' }),
  perm('master-pages', 'VR', { name: 'Pages', route: '/master/pages' }),
  perm('uom', 'VR', { name: 'Units of Measure', route: '/master/uom' }),
  perm('stores', 'VR', { name: 'Stores', route: '/master/stores' }),
  perm('stock-addition', 'VR', { name: 'Stock Entries', route: '/inventory/stock-addition' }),
  perm('stock-position', 'VR', { name: 'Stock Position', route: '/inventory/stock-position' }),
  perm('stock-report', 'VR', { name: 'Stock Ledger', route: '/reports/stock' }),
  perm('bank-accounts', 'VRWUD', { name: 'Bank Accounts', route: '/accounts/bank-accounts' }),
  perm('bank-transactions', 'VRWUD', { name: 'Bank Transactions', route: '/accounts/bank-transactions' }),
  perm('receipts', 'VRWUD', { name: 'Receipts', route: '/cash-flow/receipts' }),
  perm('payments', 'VRWUD', { name: 'Payments', route: '/cash-flow/payments' }),
  perm('expense-bills', 'VRWUD', { name: 'Expense Bills', route: '/accounts/expense-bills' }),
  perm('journal-vouchers', 'VRWUD', { name: 'Journal Vouchers', route: '/accounts/journal-vouchers' }),
  perm('ledger', 'VR', { name: 'General Ledger', route: '/accounts/ledger' }),
  perm('profit-and-loss', 'VR', { name: 'Profit & Loss', route: '/accounts/profit-and-loss' }),
  perm('balance-sheet', 'VR', { name: 'Balance Sheet', route: '/accounts/balance-sheet' }),
  perm('gstr1', 'VR', { name: 'GSTR-1', route: '/reports/gstr1' }),
  perm('tally-upload', 'VR', { name: 'Tally Upload', route: '/reports/tally' }),
  perm('goods-receipts', 'VRW', { name: 'Goods Receipt Notes', route: '/purchase/grn' }),
  perm('store-credit-notes', 'VRW', { name: 'Store Credit Notes', route: '/purchase/store-credit-notes' }),
  perm('incoming-inspection', 'VRW', { name: 'Incoming Inspection', route: '/inspection/incoming' }),
  perm('purchase-bills', 'VRW', { name: 'Purchase Bills', route: '/purchase/bills' }),
  perm('debit-notes', 'VRW', { name: 'Debit Notes', route: '/purchase/debit-notes' }),
  perm('subcontract-orders', 'VR', { name: 'Subcontract Orders', route: '/purchase/subcontract-orders' }),
  perm('subcontract-challans', 'VRW', { name: 'Subcontract Challans', route: '/purchase/subcontract-challans' }),
  perm('quotations', 'VRW', { name: 'Quotations', route: '/sales/quotations' }),
  perm('leads', 'VRW', { name: 'Leads', route: '/sales/leads' }),
  perm('proforma-invoices', 'VRW', { name: 'Proforma Invoices', route: '/sales/proforma-invoices' }),
  perm('credit-notes', 'VRW', { name: 'Credit Notes', route: '/sales/credit-notes' }),
  perm('enquiries', 'VRW', { name: 'Customer Enquiries', route: '/sales/enquiries' }),
  perm('checklists', 'VRW', { name: 'Checklists', route: '/master/checklists' }),
  perm('master-upload', 'VRW', { name: 'Excel Upload', route: '/master/excel-upload' }),
  perm('currencies', 'VRWU', { name: 'Currencies', route: '/master/currencies' }),
  perm('categories', 'VRWU', { name: 'Categories', route: '/master/categories' }),
  perm('hsn-codes', 'VRWU', { name: 'HSN / SAC Codes', route: '/master/hsn-codes' }),
  perm('materials', 'VRWU', { name: 'Materials', route: '/master/materials' }),
  perm('processes', 'VRWU', { name: 'Processes', route: '/master/processes' }),
  perm('machines', 'VRWU', { name: 'Machine Register', route: '/maintenance/machines' }),
  perm('terms', 'VRWU', { name: 'Terms & Conditions', route: '/master/terms' }),
  perm('rejection-reasons', 'VRWU', { name: 'Rejection Reasons', route: '/master/rejection-reasons' }),
  perm('bill-of-materials', 'VRWU', { name: 'Bill of Materials', route: '/production/bom' }),
  perm('delivery-challans', 'VRW', { name: 'Delivery Challans', route: '/sales/delivery-challans' }),
  perm('job-cards', 'VR', { name: 'Job Cards', route: '/production/job-cards', isImplemented: false }),
  perm('labour-work-orders', 'VRW', { name: 'Labour Work Orders', route: '/sales/labour-work-orders' }),
  perm('labour-challans', 'VRW', { name: 'Labour Delivery Challans', route: '/sales/labour-challans' }),
  perm('labour-work-invoices', 'VRW', { name: 'Labour Work Invoices', route: '/sales/labour-work-invoices' }),
];

function renderApp(route: string, pages = ALL_PAGES) {
  signIn();
  const spy = mockApi([['GET', '/api/me/permissions', { role: 'Admin', pages }], ...EMPTY]);
  renderWithProviders(<App />, route);
  return spy;
}

describe('App routing', () => {
  it.each([
    ['/', 'Dashboard'],
    ['/analytics', 'Analytics'],
    ['/assistant', 'AI Assistant'],
    ['/messages', 'Messages'],
    ['/master/customers', 'Customers'],
    ['/master/vendors', 'Vendors'],
    ['/purchase/orders', 'Purchase orders'],
    ['/purchase/orders/new', 'New purchase order'],
    ['/planning/authorisation', 'Authorisation'],
    ['/purchase/grn', 'Goods received notes'],
    ['/purchase/grn/new', 'New goods received note'],
    ['/purchase/store-credit-notes', 'Store credit notes'],
    ['/purchase/store-credit-notes/new', 'New store credit note'],
    ['/inspection/incoming', 'Incoming inspection'],
    ['/purchase/bills', 'Purchase bills'],
    ['/purchase/bills/new', 'New purchase bill'],
    ['/purchase/debit-notes', 'Debit notes'],
    ['/purchase/debit-notes/new', 'New debit note'],
    ['/purchase/subcontract-orders', 'Subcontract orders'],
    ['/purchase/subcontract-challans', 'Subcontract challans'],
    ['/purchase/subcontract-challans/new', 'New subcontract challan'],
    ['/sales/proforma-invoices', 'Proforma invoices'],
    ['/sales/proforma-invoices/new', 'New proforma invoice'],
    ['/sales/credit-notes', 'Credit notes'],
    ['/sales/credit-notes/new', 'New credit note'],
    ['/sales/labour-work-orders', 'Labour work orders'],
    ['/sales/labour-work-orders/new', 'Receive customer material'],
    ['/sales/labour-challans', 'Labour delivery challans'],
    ['/sales/labour-challans/new', 'New labour delivery challan'],
    ['/sales/labour-work-invoices', 'Labour invoices'],
    ['/sales/labour-work-invoices/new', 'New labour invoice'],
    ['/sales/leads', 'Leads'],
    ['/sales/leads/new', 'New lead'],
    ['/sales/enquiries', 'Customer enquiries'],
    ['/sales/enquiries/new', 'New enquiry'],
    ['/master/checklists', 'Checklists'],
    ['/master/excel-upload', 'Excel upload'],
    ['/master/currencies', 'Currencies'],
    ['/master/sessions', 'Active Sessions'],
    ['/master/categories', 'Categories'],
    ['/master/hsn-codes', 'HSN / SAC codes'],
    ['/master/materials', 'Materials'],
    ['/master/processes', 'Processes'],
    ['/maintenance/machines', 'Machine register'],
    ['/master/terms', 'Terms & conditions'],
    ['/master/rejection-reasons', 'Rejection reasons'],
    ['/production/bom', 'Bills of materials'],
    ['/production/bom/new', 'New bill of materials'],
    ['/sales/quotations', 'Quotations'],
    ['/sales/quotations/new', 'New quotation'],
    ['/sales/delivery-challans', 'Delivery challans'],
    ['/sales/delivery-challans/new', 'New delivery challan'],
    ['/master/items', 'Items'],
    ['/master/products', 'Items'], // old link: Products became Items
    ['/sales/customer-po', 'Customer P.O.'],
    ['/sales/customer-po/new', 'New customer P.O.'],
    ['/production/work-orders', 'Work orders'],
    ['/production/work-orders/new', 'New work order'],
    ['/sales/invoices', 'Sales invoices'],
    ['/sales/invoices/new', 'New invoice'],
    ['/inventory/stock-details', 'Stock details'],
    ['/sales/orders', 'Orders'],
    ['/master/users', 'Users'],
    ['/master/user-rights', 'User rights'],
    ['/master/role-rights', 'Role rights'],
    ['/master/pages', 'Settings'], // the Pages master moved to Settings › Pages
    ['/master/uom', 'Units of measure'],
    ['/master/stores', 'Stores'],
    ['/inventory/stock-addition', 'Stock entries'],
    ['/inventory/stock-addition/new', 'New stock entry'],
    ['/inventory/stock-position', 'Stock position'],
    ['/reports/stock', 'Stock ledger'],
    ['/accounts/bank-accounts', 'Bank accounts'],
    ['/accounts/bank-transactions', 'Bank transactions'],
    ['/cash-flow/receipts', 'Receipts'],
    ['/cash-flow/receipts/new', 'New receipt'],
    ['/cash-flow/payments', 'Payments'],
    ['/cash-flow/payments/new', 'New payment'],
    ['/accounts/expense-bills', 'Expense bills'],
    ['/accounts/expense-bills/new', 'New expense bill'],
    ['/accounts/journal-vouchers', 'Journal vouchers'],
    ['/accounts/journal-vouchers/new', 'New journal voucher'],
    ['/accounts/ledger', 'General ledger'],
    ['/accounts/profit-and-loss', 'Profit & loss'],
    ['/accounts/balance-sheet', 'Balance sheet'],
    ['/reports/gstr1', 'GSTR-1'],
    ['/reports/tally', 'Tally upload'],
    ['/settings', 'Settings'],
    ['/settings/security', 'Settings'],
    ['/settings/print-templates', 'Settings'],
    ['/settings/billing', 'Settings'],
  ])('%s opens the %s screen', async (route, heading) => {
    renderApp(route);
    expect(await screen.findByRole('heading', { level: 1, name: heading })).toBeInTheDocument();
  });

  it.each([
    ['/sales/customer-po/p1/print', 'CPO-00001'],
    ['/sales/proforma-invoices/pi1/print', 'PI/001/2026-27'],
    ['/sales/credit-notes/cn1/print', 'CN/001/2026-27'],
    ['/sales/labour-work-invoices/li1/print', 'LI/001/2026-27'],
    ['/production/work-orders/w1/print', 'WO-00001'],
  ])('%s opens the print screen of %s (no menu)', async (route, number) => {
    renderApp(route);
    expect(await screen.findByRole('link', { name: `‹ Back to ${number}` })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Print' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Sign out' })).toBeNull();
  });

  it('a page without a screen shows Coming soon', async () => {
    renderApp('/production/job-cards');
    expect(await screen.findByRole('heading', { name: 'Coming soon' })).toBeInTheDocument();
  });

  it('an unknown route goes to the dashboard', async () => {
    renderApp('/no/such/page');
    expect(await screen.findByRole('heading', { level: 1, name: 'Dashboard' })).toBeInTheDocument();
  });

  it.each([
    ['/customer', 'Customers'],
    ['/user', 'Users'],
    ['/userrights', 'User rights'],
  ])('legacy V.SMART path %s redirects to %s', async (route, heading) => {
    renderApp(route);
    expect(await screen.findByRole('heading', { level: 1, name: heading })).toBeInTheDocument();
  });

  it('a screen the user may not read shows No access and never loads its data', async () => {
    const spy = renderApp('/analytics', ALL_PAGES.filter((p) => p.pageKey !== 'analytics'));
    expect(await screen.findByRole('heading', { name: 'No access' })).toBeInTheDocument();
    expect(calls(spy).some((c) => c.includes('/api/analytics'))).toBe(false);
  });

  it('signed-out users are sent to the login page', async () => {
    mockApi(EMPTY);
    renderWithProviders(<App />, '/master/customers');
    expect(await screen.findByRole('button', { name: /sign in|log in/i })).toBeInTheDocument();
  });

  it('Sign out ends the session on the server and returns to login', async () => {
    const spy = renderApp('/');
    await screen.findByRole('heading', { level: 1, name: 'Dashboard' });
    await userEvent.click(screen.getByRole('button', { name: 'Sign out' }));
    await waitFor(() => expect(calls(spy)).toContain('POST /api/auth/logout'));
    expect(localStorage.getItem(USER_KEY)).toBeNull();
    expect(await screen.findByRole('button', { name: /sign in|log in/i })).toBeInTheDocument();
  });
});

describe('Reopens where the user left off', () => {
  const KEY = 'erp:last-page';
  const AUTH = { expiresAt: '2030-01-01', user: { id: 'u1', email: 'admin@demo.com', fullName: 'Demo Admin',
    role: 'Admin', organizationId: '11111111-1111-1111-1111-111111111111' } };

  async function signInThroughTheForm() {
    await userEvent.type(screen.getByLabelText(/email/i), 'admin@demo.com');
    await userEvent.type(screen.getByLabelText(/password/i), 'Admin@123');
    await userEvent.click(screen.getByRole('button', { name: /sign in/i }));
  }

  it('after signing in, opens the last page of this user instead of the Dashboard', async () => {
    localStorage.setItem(KEY, JSON.stringify({ u1: '/master/customers' }));
    const spy = mockApi([['POST', '/api/auth/login', AUTH], ['GET', '/api/me/permissions', { role: 'Admin', pages: ALL_PAGES }], ...EMPTY]);
    renderWithProviders(<App />, '/login');
    await signInThroughTheForm();
    expect(await screen.findByRole('heading', { level: 1, name: 'Customers' })).toBeInTheDocument();
    expect(calls(spy)).not.toContain('GET /api/dashboard/stats'); // the Dashboard never rendered
  });

  it('with no remembered page, signing in shows the Dashboard', async () => {
    mockApi([['POST', '/api/auth/login', AUTH], ['GET', '/api/me/permissions', { role: 'Admin', pages: ALL_PAGES }], ...EMPTY]);
    renderWithProviders(<App />, '/login');
    await signInThroughTheForm();
    expect(await screen.findByRole('heading', { level: 1, name: 'Dashboard' })).toBeInTheDocument();
  });

  it('also reopens after sign out and sign in again in the same tab', async () => {
    renderApp('/master/items');
    expect(await screen.findByRole('heading', { level: 1, name: 'Items' })).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Sign out' }));
    mockApi([['POST', '/api/auth/login', AUTH], ['POST', '/api/auth/logout', undefined],
      ['GET', '/api/me/permissions', { role: 'Admin', pages: ALL_PAGES }], ...EMPTY]);
    await signInThroughTheForm();
    expect(await screen.findByRole('heading', { level: 1, name: 'Items' })).toBeInTheDocument();
  });

  it('a page load on the start page reopens the last page; the Dashboard stays reachable', async () => {
    localStorage.setItem(KEY, JSON.stringify({ u1: '/master/customers' }));
    renderApp('/');
    expect(await screen.findByRole('heading', { level: 1, name: 'Customers' })).toBeInTheDocument();
    await userEvent.click(screen.getByRole('link', { name: 'Dashboard' }));
    expect(await screen.findByRole('heading', { level: 1, name: 'Dashboard' })).toBeInTheDocument();
  });

  it("a direct link wins, and another user's page or a bad value is ignored", async () => {
    localStorage.setItem(KEY, JSON.stringify({ u1: '/master/customers' }));
    renderApp('/master/items');
    expect(await screen.findByRole('heading', { level: 1, name: 'Items' })).toBeInTheDocument();
  });

  it.each([[{ someoneElse: '/master/customers' }], [{ u1: '//evil.example/x' }]])('ignores %j', async (saved) => {
    localStorage.setItem(KEY, JSON.stringify(saved));
    renderApp('/');
    expect(await screen.findByRole('heading', { level: 1, name: 'Dashboard' })).toBeInTheDocument();
  });
});
