import { fireEvent, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { LedgerStatement, TrialBalance } from '../../api/client';
import { calls, jsonResponse, perm, renderScreen, type Route } from '../../test/utils';
import { toCsv } from './csv';
import { LedgerPage } from './LedgerPage';

const balance: TrialBalance = {
  from: '2026-04-01', to: '2026-12-17', openingDebit: 1000, openingCredit: 1000, debit: 2360, credit: 2360, closingDebit: 3180, closingCredit: 3180,
  rows: [
    { key: 'opening-difference', name: 'Difference in opening balances', group: 'Suspense A/c', opening: -1000, debit: 0, credit: 0, closing: -1000 },
    { key: 'customer:c1', name: 'Acme', group: 'Sundry Debtors', opening: 0, debit: 1180, credit: 1180, closing: 0 },
    { key: 'bank:b1', name: 'Main bank', group: 'Bank Accounts', opening: 1000, debit: 1180, credit: 0, closing: 2180 },
    { key: 'account:Sales', name: 'Sales', group: 'Sales Accounts', opening: 0, debit: 0, credit: 1000, closing: -1000 },
  ],
};
const statement: LedgerStatement = {
  key: 'customer:c1', name: 'Acme', group: 'Sundry Debtors', from: '2026-04-01', to: '2026-12-17', opening: 0, debit: 1180, credit: 1180, closing: 0,
  rows: [
    { id: 'i1', date: '2026-11-02', type: 'Sales', number: 'SI-00001', route: '/sales/invoices/i1', against: 'Sales', reference: null, debit: 1180, credit: 0, balance: 1180 },
    { id: 'r1', date: '2026-11-05', type: 'Receipt', number: 'RCT/001/2026-27', route: '/cash-flow/receipts/r1', against: 'Main bank', reference: 'UTR1', debit: 0, credit: 1180, balance: 0 },
  ],
};
const P = [perm('ledger', 'VR'), perm('sales-invoices', 'VR', { route: '/sales/invoices' }), perm('receipts', '', { route: '/cash-flow/receipts' })];
const routes: Route[] = [['GET', '/api/ledger?*', balance], ['GET', '/api/ledger/statement?*', statement]];

let saved: { name: string; text: Promise<string> }[];
beforeEach(() => {
  saved = [];
  let blob: Blob;
  URL.createObjectURL = vi.fn((b: Blob) => { blob = b; return 'blob:x'; }) as typeof URL.createObjectURL;
  URL.revokeObjectURL = vi.fn();
  vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) {
    saved.push({ name: this.download, text: new Promise((done) => { const r = new FileReader(); r.onload = () => done(String(r.result)); r.readAsText(blob); }) });
  });
});
afterEach(() => { vi.restoreAllMocks(); localStorage.clear(); });

describe('General ledger', () => {
  it('shows the trial balance by group, finds a ledger and opens it', async () => {
    const { fetch } = renderScreen(<LedgerPage />, P, routes, '/?from=2026-04-01&to=2026-12-17');
    const table = await screen.findByRole('table', { name: 'Trial balance' });
    expect(calls(fetch)).toContain('GET /api/ledger?from=2026-04-01&to=2026-12-17');
    expect(within(table).getByRole('row', { name: /^Main bank/ })).toHaveTextContent('₹2,180.00 Dr');
    expect(within(table).getByRole('row', { name: /^Sales ₹/ })).toHaveTextContent('₹1,000.00 Cr');
    expect(within(table).getByRole('row', { name: /^Total Dr/ })).toHaveTextContent('₹3,180.00');
    await userEvent.type(screen.getByRole('searchbox', { name: 'Find a ledger' }), 'debtors');
    expect(within(table).queryByText('Main bank')).toBeNull();
    expect(within(table).queryByText('Total Dr')).toBeNull();   // totals of a part would look like an error
    await userEvent.click(within(table).getByRole('link', { name: 'Acme' }));

    const entries = await screen.findByRole('table', { name: 'Entries' });
    expect(screen.getByRole('heading', { name: 'Acme' })).toBeInTheDocument();
    expect(calls(fetch)).toContain('GET /api/ledger/statement?key=customer%3Ac1&from=2026-04-01&to=2026-12-17');
    expect(within(entries).getByRole('link', { name: 'SI-00001' })).toHaveAttribute('href', '/sales/invoices/i1');
    expect(within(entries).getByText('RCT/001/2026-27').closest('a')).toBeNull();   // no right to open receipts
    await userEvent.click(screen.getByRole('link', { name: 'General ledger' }));
    expect(await screen.findByRole('table', { name: 'Trial balance' })).toBeInTheDocument();
  });

  it('keeps to one financial year and waits for a complete date', async () => {
    const { fetch } = renderScreen(<LedgerPage />, P, routes, '/?from=2026-04-01&to=2026-12-17');
    await screen.findByRole('table', { name: 'Trial balance' });
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Financial year' }), '2025-26');
    await vi.waitFor(() => expect(calls(fetch)).toContain('GET /api/ledger?from=2025-04-01&to=2026-03-31'));
    const before = calls(fetch).length;
    fireEvent.change(screen.getByLabelText('To'), { target: { value: '' } });
    expect(calls(fetch)).toHaveLength(before);
    fireEvent.change(screen.getByLabelText('To'), { target: { value: '2025-06-30' } });
    await vi.waitFor(() => expect(calls(fetch)).toContain('GET /api/ledger?from=2025-04-01&to=2025-06-30'));
  });

  it('saves a ledger for Excel', async () => {
    renderScreen(<LedgerPage />, P, routes, '/?ledger=customer:c1&from=2026-04-01&to=2026-12-17');
    await userEvent.click(await screen.findByRole('button', { name: 'Download CSV' }));
    expect(saved[0].name).toBe('Ledger_Acme_2026-04-01_2026-12-17.csv');
    expect(await saved[0].text).toContain('2026-11-02,Sales,SI-00001,Sales,,1180,0,1180,Dr\r\n');
  });

  it('shows why there is nothing', async () => {
    const first = renderScreen(<LedgerPage />, P, [['GET', '/api/ledger?*', { ...balance, rows: [] }]]);
    expect(await screen.findByText(/Nothing is booked yet/)).toBeInTheDocument();
    first.unmount();
    renderScreen(<LedgerPage />, P, [['GET', '/api/ledger/statement?*', () => jsonResponse({ title: 'There is no such ledger.' }, 404)]], '/?ledger=x');
    expect(await screen.findByRole('alert')).toHaveTextContent('There is no such ledger.');
  });

  it('writes CSV that Excel neither breaks nor runs', () => {
    expect(toCsv([['a,"b"', -5, null], ['=1+1', '@x', 'ok']])).toBe('\uFEFF"a,""b""",-5,\r\n\'=1+1,\'@x,ok');
  });
});
