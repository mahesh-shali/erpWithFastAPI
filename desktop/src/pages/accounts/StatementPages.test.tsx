import { fireEvent, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { BalanceSheet, ProfitAndLoss } from '../../api/client';
import { calls, jsonResponse, perm, renderScreen } from '../../test/utils';
import { saveFile } from '../../components/download';
import { BalanceSheetPage, ProfitAndLossPage } from './StatementPages';

vi.mock('../../components/download', () => ({ saveFile: vi.fn() }));
afterEach(() => { vi.clearAllMocks(); localStorage.clear(); });

const profit: ProfitAndLoss = {
  from: '2026-04-01', to: '2026-12-17',
  income: [{ name: 'Sales Accounts', amount: 1000, lines: [{ key: 'account:Sales', name: 'Sales', amount: 1000 }] }],
  costs: [
    { name: 'Opening stock', amount: 300, lines: [{ key: null, name: 'In the stores', amount: 300 }] },
    { name: 'Stock put in without a purchase', amount: 50, lines: [{ key: null, name: 'Stock put in without a purchase', amount: 50 }] },
    { name: 'Less: closing stock', amount: -150, lines: [{ key: null, name: 'In the stores', amount: -150 }] },
  ],
  grossProfit: 800, otherIncome: [], expenses: [{ name: 'Indirect Expenses', amount: 900, lines: [{ key: 'expense:RENT', name: 'Rent', amount: 900 }] }],
  netProfit: -100, notes: ['Opening stock was not bought here.'],
};
const sheet: BalanceSheet = {
  date: '2026-12-17', totalLiabilities: 250, totalAssets: 250, notes: [],
  liabilities: [{ name: 'Profit & Loss A/c', amount: 250, lines: [{ key: null, name: 'Earlier financial years', amount: 350 }, { key: 'profit-this-year', name: 'This financial year', amount: -100 }] }],
  assets: [{ name: 'Sundry Debtors', amount: 250, lines: [{ key: 'customer:c1', name: 'Acme', amount: 250 }] }],
};
const P = [perm('profit-and-loss', 'VR'), perm('balance-sheet', 'VR'), perm('ledger', 'VR')];
const PROFIT = '/api/financial-statements/profit-and-loss?*', SHEET = '/api/financial-statements/balance-sheet?*';

describe('Profit and loss', () => {
  it('goes from income to the net loss, with every account behind it', async () => {
    const { fetch } = renderScreen(<ProfitAndLossPage />, P, [['GET', PROFIT, profit]], '/?from=2026-04-01&to=2026-12-17');
    const table = await screen.findByRole('table', { name: 'Profit and loss' });
    expect(calls(fetch)).toContain('GET /api/financial-statements/profit-and-loss?from=2026-04-01&to=2026-12-17');
    const row = (name: RegExp) => within(table).getByRole('row', { name });
    expect(row(/^Total cost/)).toHaveTextContent('₹200.00');
    expect(row(/^Gross profit/)).toHaveTextContent('₹800.00');
    expect(row(/^Net loss/)).toHaveTextContent('(₹100.00)');
    expect(row(/^Less: closing stock/)).toHaveTextContent('(₹150.00)');
    expect(within(table).getAllByText('Stock put in without a purchase')).toHaveLength(1);
    expect(within(table).getByRole('link', { name: 'Rent' })).toHaveAttribute('href', '/accounts/ledger?ledger=expense%3ARENT&from=2026-04-01&to=2026-12-17');
    expect(screen.getByText('Opening stock was not bought here.')).toBeInTheDocument();

    await userEvent.click(screen.getByRole('checkbox', { name: 'Show every account' }));
    expect(within(table).queryByText('Rent')).toBeNull();
    await userEvent.click(screen.getByRole('button', { name: 'Download CSV' }));
    const file = vi.mocked(saveFile).mock.calls[0][0];
    expect(file.fileName).toBe('Profit_and_loss_2026-04-01_2026-12-17.csv');
    expect(file.content).toContain('Expenses,Indirect Expenses,Rent,900\r\nNet loss,,,-100');
  });

  it('asks again for another year, and says when there is nothing or it fails', async () => {
    const { fetch, unmount } = renderScreen(<ProfitAndLossPage />, P, [['GET', PROFIT, { ...profit, income: [], costs: [], expenses: [] }]]);
    expect(await screen.findByText(/Nothing was earned or spent/)).toBeInTheDocument();
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Financial year' }), '2025-26');
    await vi.waitFor(() => expect(calls(fetch)).toContain('GET /api/financial-statements/profit-and-loss?from=2025-04-01&to=2026-03-31'));
    unmount();
    renderScreen(<ProfitAndLossPage />, P, [['GET', PROFIT, () => jsonResponse({ title: 'Choose dates inside one financial year.' }, 400)]]);
    expect(await screen.findByRole('alert')).toHaveTextContent('Choose dates inside one financial year.');
  });
});

describe('Balance sheet', () => {
  it('shows both sides and leads to the accounts and the profit', async () => {
    const { fetch } = renderScreen(<BalanceSheetPage />, P, [['GET', SHEET, sheet]], '/?date=2026-12-17');
    const owed = await screen.findByRole('table', { name: 'Liabilities' }), owned = screen.getByRole('table', { name: 'Assets' });
    expect(within(owed).getByRole('row', { name: /^Total liabilities/ })).toHaveTextContent('₹250.00');
    expect(within(owned).getByRole('row', { name: /^Total assets/ })).toHaveTextContent('₹250.00');
    expect(within(owed).getByRole('link', { name: 'This financial year' })).toHaveAttribute('href', '/accounts/profit-and-loss?from=2026-04-01&to=2026-12-17');
    expect(within(owed).getByText('Earlier financial years').closest('a')).toBeNull();
    expect(within(owned).getByRole('link', { name: 'Acme' })).toHaveAttribute('href', '/accounts/ledger?ledger=customer%3Ac1&from=2026-04-01&to=2026-12-17');

    const before = calls(fetch).length;
    fireEvent.change(screen.getByLabelText('On'), { target: { value: '' } });
    expect(calls(fetch)).toHaveLength(before);
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Financial year' }), '2024-25');
    await vi.waitFor(() => expect(calls(fetch)).toContain('GET /api/financial-statements/balance-sheet?date=2025-03-31'));
  });

  it('gives no links to screens the user may not open, and says when nothing is booked', async () => {
    const { unmount } = renderScreen(<BalanceSheetPage />, [perm('balance-sheet', 'VR')], [['GET', SHEET, sheet]]);
    expect((await screen.findByText('Acme')).closest('a')).toBeNull();
    expect(screen.getByText('This financial year').closest('a')).toBeNull();
    unmount();
    renderScreen(<BalanceSheetPage />, P, [['GET', SHEET, { ...sheet, liabilities: [], assets: [] }]]);
    expect(await screen.findByText(/Nothing is booked up to this day/)).toBeInTheDocument();
  });
});
