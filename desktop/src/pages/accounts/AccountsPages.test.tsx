import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Route as R, Routes } from 'react-router-dom';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { BankAccount, BankStatement, ExpenseBill, Money, OpenItem, Settlement } from '../../api/client';
import { calls, jsonResponse, perm, renderScreen, type Route } from '../../test/utils';
import { BankAccountsPage, BankTransactionsPage } from './BankPages';
import { DocumentMoney } from './DocumentMoney';
import { ExpenseBillPage, ExpenseBillsPage } from './ExpenseBillPages';
import { PaymentPage, PaymentsPage, ReceiptPage, ReceiptsPage } from './MoneyPages';

const bank: BankAccount = {
  id: 'a1', name: 'HDFC Current', accountType: 'Bank', bankName: 'HDFC', accountNo: '50200011112222', ifsc: 'HDFC0001234', openingBalance: 1000, openingDate: '2026-11-01',
  isActive: true, balance: 900, clearedBalance: 1000,
};
const cash: BankAccount = { ...bank, id: 'a2', name: 'Cash box', accountType: 'Cash', bankName: null, accountNo: null, ifsc: null };
const open = (over: Partial<OpenItem> = {}): OpenItem => ({
  kind: 'purchase-bill', documentId: 'b1', number: 'PB/001/2026-27', reference: 'INV-7', date: '2026-11-02', dueDate: '2026-11-20', partyId: 'v1', party: 'Steel Mills',
  total: 1200, noted: 100, settled: 100, outstanding: 1000, ...over,
});
const second = open({ kind: 'expense-bill', documentId: 'b2', number: 'EXP/001/2026-27', reference: null, dueDate: '2999-01-01', outstanding: 500, total: 500, noted: 0, settled: 0 });
const money = (over: Partial<Money> = {}): Money => ({
  id: 'm1', number: 'PMT/001/2026-27', kind: 'Payment', date: '2026-11-21', accountId: 'a1', account: 'HDFC Current', partyId: 'v1', party: 'Steel Mills', head: null, mode: 'NEFT',
  reference: 'UTR1', amount: 800, unallocated: 200, remarks: null, status: 'Submitted', clearedOn: null, amountInWords: 'Rupees Eight Hundred Only', createdBy: 'Asha',
  createdAt: '2026-11-21T00:00:00Z', cancelledAt: null,
  allocations: [{ kind: 'purchase-bill', documentId: 'b1', number: 'PB/001/2026-27', date: '2026-11-02', total: 1200, amount: 600, deduction: 20 }], ...over,
});
const page = (items: unknown[]) => ({ items, page: 1, pageSize: 25, total: items.length });
const lookup = (canRecord = true, accounts = [bank, cash]): Route => ['GET', '/api/bank-accounts/lookup', { canRecord, accounts }];
const ALL = [perm('receipts', 'VRWUD'), perm('payments', 'VRWUD'), perm('bank-accounts', 'VRWUD'), perm('bank-transactions', 'VRWUD'), perm('expense-bills', 'VRWUD'),
  perm('purchase-bills', 'VR')];
const payments: Route[] = [lookup(), ['GET', '/api/payments/open', [open(), second]], ['GET', '/api/payments?*', page([money()])]];
const body = (f: ReturnType<typeof renderScreen>['fetch'], method: string) =>
  JSON.parse(String(f.mock.calls.filter(([, i]) => i?.method === method).at(-1)![1]!.body));
const at = (path: string, element: React.ReactElement) => <Routes><R path={path} element={element} /></Routes>;

afterEach(() => { vi.restoreAllMocks(); localStorage.clear(); });

describe('Payments and receipts', () => {
  it('lists the bills to pay with what is overdue, and what was paid', async () => {
    renderScreen(<PaymentsPage />, ALL, payments);
    const bills = await screen.findByRole('table', { name: 'Bills to pay' });
    const row = (await within(bills).findByRole('link', { name: 'PB/001/2026-27' })).closest('tr')!;
    expect(row).toHaveTextContent('₹1,000.00');
    expect(row).toHaveTextContent('Overdue');
    expect(screen.getByText('₹1,000.00 overdue')).toBeInTheDocument();
    expect(await screen.findByRole('link', { name: 'Pay PB/001/2026-27' })).toHaveAttribute('href', '/cash-flow/payments/new?partyId=v1&documentId=b1');
    expect(within(screen.getByRole('table', { name: 'Payments' })).getByRole('row', { name: /PMT\/001/ })).toHaveTextContent('₹200.00 advance');
  });

  it('asks for a bank account first, and for the plan when it is missing', async () => {
    const first = renderScreen(<PaymentsPage />, ALL, [lookup(true, []), ...payments.slice(1)]);
    expect(await screen.findByRole('link', { name: 'add a bank account or cash box' })).toHaveAttribute('href', '/accounts/bank-accounts');
    expect(screen.queryByRole('link', { name: 'New payment' })).toBeNull();
    first.unmount();
    renderScreen(<PaymentsPage />, ALL, [lookup(false), ...payments.slice(1)]);
    expect(await screen.findByRole('region', { name: 'Plan needed' })).toHaveTextContent('Pro Max');
    expect(screen.getByRole('link', { name: 'See the plans' })).toHaveAttribute('href', '/settings/billing');
    expect(await screen.findByRole('link', { name: 'PMT/001/2026-27' })).toBeInTheDocument(); // old entries stay readable
    expect(screen.queryByRole('link', { name: /^Pay / })).toBeNull();
  });

  it('finds receipts with an advance left', async () => {
    const { fetch } = renderScreen(<ReceiptsPage />, ALL, [lookup(), ['GET', '/api/receipts/open', []], ['GET', '/api/receipts*', page([])]]);
    expect(await screen.findByText('No invoice is waiting for money.')).toBeInTheDocument();
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Show' }), 'advances');
    await waitFor(() => expect(calls(fetch)).toContain('GET /api/receipts?advances=true&page=1'));
  });

  const form: Route[] = [lookup(), ['GET', '/api/purchase/lookups/vendors', [{ id: 'v1', name: 'Steel Mills' }]], ['GET', '/api/payments/open?partyId=v1', [open(), second]],
    ['POST', '/api/payments', money()], ['GET', '/api/payments/m1', money()]];

  it('pays a bill less TDS: the amount follows until it is typed', async () => {
    const { fetch } = renderScreen(at('/cash-flow/payments/:id', <PaymentPage />), ALL, form, '/cash-flow/payments/new?partyId=v1&documentId=b1');
    expect(await screen.findByLabelText('Amount PB/001/2026-27')).toHaveValue(1000);
    expect(screen.getByLabelText('Amount')).toHaveValue(1000);
    fireEvent.change(screen.getByLabelText('Amount PB/001/2026-27'), { target: { value: '980' } });
    fireEvent.change(screen.getByLabelText('Deduction PB/001/2026-27'), { target: { value: '20' } });
    expect(screen.getByLabelText('Amount')).toHaveValue(980);
    await userEvent.click(screen.getByRole('button', { name: 'Record payment' }));
    expect(await screen.findByRole('heading', { name: /PMT\/001/ })).toBeInTheDocument();
    expect(body(fetch, 'POST')).toMatchObject({ accountId: 'a1', partyId: 'v1', head: null, amount: 980, allocations: [{ kind: 'purchase-bill', documentId: 'b1', amount: 980, deduction: 20 }] });
  });

  it('fills the oldest first, shows the advance, and refuses more than is open', async () => {
    const { fetch } = renderScreen(at('/cash-flow/payments/:id', <PaymentPage />), ALL, form, '/cash-flow/payments/new?partyId=v1');
    await screen.findByLabelText('Amount EXP/001/2026-27');
    fireEvent.change(screen.getByLabelText('Amount'), { target: { value: '1800' } });
    await userEvent.click(screen.getByRole('button', { name: 'Fill, oldest first' }));
    expect(screen.getByLabelText('Amount PB/001/2026-27')).toHaveValue(1000);
    expect(screen.getByLabelText('Amount EXP/001/2026-27')).toHaveValue(500);
    expect(screen.getByText('₹300.00')).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('Amount EXP/001/2026-27'), { target: { value: '501' } });
    expect(screen.getByLabelText('Amount')).toHaveValue(1800);
    await userEvent.click(screen.getByRole('button', { name: 'Record payment' }));
    expect(screen.getByRole('alert')).toHaveTextContent('Only ₹500.00 of EXP/001/2026-27 is open.');
    fireEvent.change(screen.getByLabelText('Amount EXP/001/2026-27'), { target: { value: '500' } });
    fireEvent.change(screen.getByLabelText('Amount'), { target: { value: '1400' } });
    await userEvent.click(screen.getByRole('button', { name: 'Record payment' }));
    expect(screen.getByRole('alert')).toHaveTextContent('the amount is only ₹1,400.00');
    expect(calls(fetch).some((c) => c.startsWith('POST'))).toBe(false);
  });

  it('records other income with a head instead of a customer', async () => {
    const { fetch } = renderScreen(at('/cash-flow/receipts/:id', <ReceiptPage />), ALL,
      [lookup(), ['GET', '/api/sales/lookups/customers', []], ['POST', '/api/receipts', jsonResponse({ title: 'HDFC Current is inactive.' }, 400)]], '/cash-flow/receipts/new');
    await waitFor(() => expect(screen.getByLabelText('Account')).toHaveValue('a1'));
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Kind' }), 'other');
    await userEvent.type(screen.getByLabelText('Income'), 'Interest received');
    await userEvent.type(screen.getByLabelText('Amount'), '45.5');
    await userEvent.click(screen.getByRole('button', { name: 'Record receipt' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('HDFC Current is inactive.');
    expect(body(fetch, 'POST')).toMatchObject({ partyId: null, head: 'Interest received', amount: 45.5, allocations: [] });
  });

  it('adjusts an advance: its own share is open again', async () => {
    const { fetch } = renderScreen(at('/cash-flow/payments/:id', <PaymentPage />), ALL,
      [lookup(), ['GET', '/api/payments/m1', money()], ['GET', '/api/payments/open?partyId=v1', [open({ outstanding: 580 }), second]],
        ['PUT', '/api/payments/m1/allocations', money({ unallocated: 0 })]], '/cash-flow/payments/m1');
    await userEvent.click(await screen.findByRole('button', { name: 'Adjust' }));
    expect((await screen.findByLabelText('Amount PB/001/2026-27')).closest('tr')).toHaveTextContent('₹1,200.00'); // 580 + 600 + 20
    fireEvent.change(screen.getByLabelText('Amount EXP/001/2026-27'), { target: { value: '200' } });
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByRole('status')).toHaveTextContent('Adjusted.');
    expect(body(fetch, 'PUT').allocations).toEqual([{ kind: 'purchase-bill', documentId: 'b1', amount: 600, deduction: 20 }, { kind: 'expense-bill', documentId: 'b2', amount: 200, deduction: 0 }]);
  });

  it('cancels only with the delete right', async () => {
    const routes: Route[] = [lookup(), ['GET', '/api/payments/m1', money()], ['POST', '/api/payments/m1/cancel', money({ status: 'Cancelled', unallocated: 0 })]];
    const view = renderScreen(at('/p/:id', <PaymentPage />), [perm('payments', 'VRWU')], routes, '/p/m1');
    await screen.findByRole('button', { name: 'Adjust' });
    expect(screen.queryByRole('button', { name: 'Cancel payment' })).toBeNull();
    view.unmount();
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    renderScreen(at('/p/:id', <PaymentPage />), ALL, routes, '/p/m1');
    await userEvent.click(await screen.findByRole('button', { name: 'Cancel payment' }));
    expect(await screen.findByText('Cancelled: none of this counts any more.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Adjust' })).toBeNull();
  });
});

describe('Money on a document', () => {
  const s = (over: Partial<Settlement>): Settlement => ({ total: 1000, noted: 0, settled: 0, outstanding: 1000, entries: [], ...over });
  const show = (data: Settlement, rights = ALL) =>
    renderScreen(<DocumentMoney kind="sales-invoice" id="i1" partyId="c1" />, rights, [['GET', '/api/receipts/settlement/sales-invoice/i1', data]]);

  it('says what is open, paid or paid too much', async () => {
    let view = show(s({ settled: 400, noted: 100, outstanding: 500, entries: [{ id: 'r1', number: 'RCT/001/2026-27', date: '2026-11-02', amount: 390, deduction: 10 }] }));
    expect(await screen.findByText('₹500.00')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Record receipt' })).toHaveAttribute('href', '/cash-flow/receipts/new?partyId=c1&documentId=i1');
    expect(screen.getByRole('listitem')).toHaveTextContent('RCT/001/2026-27 · 2 Nov 2026 · ₹390.00 + ₹10.00 TDS / deduction');
    view.unmount();
    view = show(s({ settled: 1000, outstanding: 0 }));
    expect(await screen.findByText(/Received in full/)).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Record receipt' })).toBeNull();
    view.unmount();
    show(s({ settled: 1000, noted: 200, outstanding: -200 }));
    expect(await screen.findByText(/too much/)).toBeInTheDocument();
  });

  it('stays out of the way without the right', async () => {
    const { fetch, container } = show(s({}), [perm('sales-invoices', 'VR')]);
    await waitFor(() => expect(calls(fetch)).toContain('GET /api/me/permissions'));
    expect(container).toBeEmptyDOMElement();
    expect(calls(fetch)).toHaveLength(1);
  });
});

describe('Expense bills', () => {
  const bill: ExpenseBill = {
    id: 'b2', number: 'EXP/001/2026-27', billDate: '2026-12-01', vendorName: 'Landlord', vendorId: 'v1', vendorTaxId: null, head: 'Rent', vendorBillNo: 'R-9', vendorBillDate: '2026-12-01',
    dueDate: '2026-12-11', remarks: null, status: 'Submitted', subTotal: 1000.25, taxTotal: 180.05, roundOff: -0.3, grandTotal: 1180, isInterState: false, amountInWords: 'Rupees', createdBy: null,
    createdAt: '', cancelledAt: null, lines: [{ lineNo: 1, description: 'Rent', sacCode: null, amount: 1000.25, taxRate: 18, taxAmount: 180.05 }],
  };

  it('lists bills with what is still to pay', async () => {
    renderScreen(<ExpenseBillsPage />, ALL, [lookup(), ['GET', '/api/expense-bills*', page([{ ...bill, outstanding: 80 }, { ...bill, id: 'b3', number: 'EXP/002/2026-27', outstanding: 0 }])]]);
    expect((await screen.findByRole('link', { name: 'EXP/001/2026-27' })).closest('tr')).toHaveTextContent('₹80.00');
    expect(screen.getByRole('link', { name: 'EXP/002/2026-27' }).closest('tr')).toHaveTextContent('Paid');
    expect(await screen.findByRole('link', { name: 'New expense bill' })).toBeInTheDocument();
  });

  it('books a bill and works out GST like the API', async () => {
    const { fetch } = renderScreen(at('/accounts/expense-bills/:id', <ExpenseBillPage />), ALL, [lookup(), ['GET', '/api/purchase/lookups/vendors', [{ id: 'v1', name: 'Landlord', paymentTermsDays: 10 }]],
      ['POST', '/api/expense-bills', bill], ['GET', '/api/expense-bills/b2', bill], ['GET', '/api/payments/settlement/expense-bill/b2', { total: 1180, noted: 0, settled: 0, outstanding: 1180, entries: [] }]],
    '/accounts/expense-bills/new');
    await screen.findByRole('option', { name: 'Landlord' });
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Vendor' }), 'v1');
    expect(screen.getByText('Blank = bill date + 10 days')).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText('Expense'), 'Rent');
    await userEvent.type(screen.getByLabelText('Vendor bill no.'), 'R-9');
    await userEvent.type(screen.getByLabelText('Description 1'), 'Rent');
    await userEvent.type(screen.getByLabelText('Amount 1'), '1000.25');
    const totals = screen.getByRole('table', { name: 'Totals' });
    expect(totals).toHaveTextContent('₹180.05');
    expect(totals).toHaveTextContent('-₹0.30');
    expect(totals).toHaveTextContent('₹1,180.00');
    await userEvent.click(screen.getByRole('button', { name: 'Book bill' }));
    expect(await screen.findByRole('link', { name: 'Pay' })).toHaveAttribute('href', '/cash-flow/payments/new?partyId=v1&documentId=b2');
    expect(body(fetch, 'POST')).toMatchObject({ vendorId: 'v1', head: 'Rent', dueDate: null, lines: [{ description: 'Rent', sacCode: null, amount: 1000.25, taxRate: 18 }] });
    expect(screen.getByRole('table', { name: 'Totals' })).toHaveTextContent('CGST');
  });
});

describe('Bank accounts and transactions', () => {
  it('adds a cash box without bank details', async () => {
    const { fetch } = renderScreen(<BankAccountsPage />, ALL, [['GET', '/api/bank-accounts', { canRecord: true, accounts: [bank] }], ['POST', '/api/bank-accounts', cash]]);
    expect(await screen.findByRole('link', { name: 'HDFC Current' })).toHaveAttribute('href', '/accounts/bank-transactions?accountId=a1');
    await userEvent.click(screen.getByRole('button', { name: 'Add account' }));
    await userEvent.type(screen.getByLabelText('Name'), 'Cash box');
    await userEvent.type(screen.getByLabelText('IFSC'), 'x');
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Type' }), 'Cash');
    expect(screen.queryByLabelText('IFSC')).toBeNull();
    await userEvent.type(screen.getByLabelText(/Opening balance/), '500');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(screen.queryByRole('form', { name: 'Add account' })).toBeNull());
    expect(body(fetch, 'POST')).toMatchObject({ name: 'Cash box', accountType: 'Cash', ifsc: null, openingBalance: 500, isActive: true });
  });

  const statement: BankStatement = {
    accountId: 'a1', account: 'HDFC Current', from: '2026-12-01', to: '2026-12-17', opening: 1000, moneyIn: 50, moneyOut: 150, closing: 900, bookBalance: 900, bankBalance: 1050, notCleared: 1,
    rows: [
      { id: 'r1', number: 'RCT/001/2026-27', kind: 'Receipt', date: '2026-12-02', details: 'Interest', mode: 'NEFT', reference: null, moneyIn: 50, moneyOut: 0, balance: 1050, clearedOn: '2026-12-03' },
      { id: 't1', number: 'TRF/001/2026-27', kind: 'Transfer', date: '2026-12-04', details: 'To Cash box', mode: 'Cheque', reference: '17', moneyIn: 0, moneyOut: 150, balance: 900, clearedOn: null },
    ],
  };

  it('shows the statement and ticks transactions off', async () => {
    const { fetch } = renderScreen(<BankTransactionsPage />, ALL, [lookup(), ['GET', '/api/bank-transactions?*', statement], ['PUT', '/api/bank-transactions/t1/cleared', undefined]]);
    expect(await screen.findByRole('link', { name: 'RCT/001/2026-27' })).toHaveAttribute('href', '/cash-flow/receipts/r1');
    expect(screen.getByRole('region', { name: 'Balances today' })).toHaveTextContent('Should be at the bank₹1,050.00');
    await userEvent.click(screen.getByRole('checkbox', { name: 'TRF/001/2026-27 is on the bank statement' }));
    expect(await screen.findByRole('status')).toHaveTextContent('TRF/001/2026-27 ticked off.');
    expect(body(fetch, 'PUT')).toEqual({ accountId: 'a1', clearedOn: '2026-12-04' });
    fireEvent.change(screen.getByLabelText('Bank date for ticks'), { target: { value: '2026-12-06' } });
    await userEvent.click(screen.getByRole('checkbox', { name: 'TRF/001/2026-27 is on the bank statement' }));
    await waitFor(() => expect(body(fetch, 'PUT').clearedOn).toBe('2026-12-06'));
    await userEvent.click(screen.getByRole('checkbox', { name: 'Only not ticked off' }));
    expect(screen.queryByRole('link', { name: 'RCT/001/2026-27' })).toBeNull();
  });

  it('has nothing to tick off for a cash box, and pays from it in cash', async () => {
    const view = renderScreen(<BankTransactionsPage />, ALL, [lookup(), ['GET', '/api/bank-transactions?*', { ...statement, accountId: 'a2' }]], '/?accountId=a2');
    await screen.findByText('Closing balance');
    expect(screen.getByRole('combobox', { name: 'Account' })).toHaveValue('a2');
    expect(screen.queryByRole('checkbox')).toBeNull();
    expect(screen.queryByText('Should be at the bank')).toBeNull();
    view.unmount();
    renderScreen(at('/cash-flow/payments/:id', <PaymentPage />), ALL, [lookup(), ['GET', '/api/purchase/lookups/vendors', []]], '/cash-flow/payments/new');
    await waitFor(() => expect(screen.getByRole('combobox', { name: 'Mode' })).toHaveValue('NEFT'));
    await userEvent.selectOptions(await screen.findByRole('combobox', { name: 'Account' }), 'a2');
    expect(screen.getByRole('combobox', { name: 'Mode' })).toHaveValue('Cash');
  });

  it('records a transfer, never into the same account', async () => {
    const { fetch } = renderScreen(<BankTransactionsPage />, ALL, [lookup(), ['GET', '/api/bank-transactions?*', statement], ['POST', '/api/bank-transactions/transfers', { id: 't2' }]]);
    await userEvent.click(await screen.findByRole('button', { name: 'Transfer between accounts' }));
    const form = screen.getByRole('form', { name: 'Transfer' });
    const to = within(form).getByRole('combobox', { name: 'To account' });
    expect(within(to).queryByRole('option', { name: 'HDFC Current' })).toBeNull();
    await userEvent.selectOptions(to, 'a2');
    await userEvent.type(within(form).getByLabelText('Amount'), '150');
    await userEvent.click(within(form).getByRole('button', { name: 'Record transfer' }));
    expect(await screen.findByRole('status')).toHaveTextContent('Transfer recorded.');
    expect(body(fetch, 'POST')).toMatchObject({ fromAccountId: 'a1', toAccountId: 'a2', amount: 150 });
    expect(screen.queryByRole('form', { name: 'Transfer' })).toBeNull();
  });
});
