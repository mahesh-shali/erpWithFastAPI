import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Route as R, Routes } from 'react-router-dom';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { JournalVoucher } from '../../api/client';
import { calls, jsonResponse, perm, renderScreen, type Route } from '../../test/utils';
import { JournalVoucherPage, JournalVouchersPage } from './JournalPages';

const ledgers = {
  groups: ['Capital Account', 'Fixed Assets', 'Indirect Expenses'],
  ledgers: [
    { key: 'ledger:l1', name: "Owner's capital", group: 'Capital Account', ownId: 'l1' },
    { key: 'opening-difference', name: 'Difference in opening balances', group: 'Suspense A/c', ownId: null },
    { key: 'expense:RENT', name: 'Rent', group: 'Indirect Expenses', ownId: null },
  ],
};
const voucher: JournalVoucher = {
  id: 'j1', number: 'JV/001/2026-27', date: '2026-11-01', narration: 'Opening capital', total: 500, status: 'Submitted', amountInWords: 'Rupees Five Hundred Only', createdBy: 'Asha',
  createdAt: '2026-11-01T00:00:00Z', cancelledAt: null,
  lines: [
    { lineNo: 1, ledger: 'opening-difference', name: 'Difference in opening balances', group: 'Suspense A/c', debit: 500, credit: 0 },
    { lineNo: 2, ledger: 'ledger:l1', name: "Owner's capital", group: 'Capital Account', debit: 0, credit: 500 },
  ],
};
const ALL = [perm('journal-vouchers', 'VRWUD'), perm('ledger', 'VR')];
const routes: Route[] = [
  ['GET', '/api/journal-vouchers/ledgers', ledgers], ['GET', '/api/journal-vouchers/j1', voucher],
  ['GET', '/api/journal-vouchers?*', { items: [voucher], page: 1, pageSize: 25, total: 1 }],
];
const one = <Routes><R path="/accounts/journal-vouchers/:id" element={<JournalVoucherPage />} /></Routes>;
const sent = (f: ReturnType<typeof renderScreen>['fetch'], method: string) => JSON.parse(String(f.mock.calls.filter(([, i]) => i?.method === method).at(-1)![1]!.body));

afterEach(() => { vi.restoreAllMocks(); localStorage.clear(); });

describe('Journal vouchers', () => {
  it('lists the vouchers and manages own ledgers', async () => {
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    const { fetch } = renderScreen(<JournalVouchersPage />, ALL, [...routes,
      ['PUT', '/api/journal-vouchers/ledgers/l1', ledgers.ledgers[0]],
      ['DELETE', '/api/journal-vouchers/ledgers/l1', () => jsonResponse({ title: 'Journal vouchers use this ledger.' }, 409)]]);
    expect(await screen.findByRole('link', { name: 'JV/001/2026-27' })).toHaveAttribute('href', '/accounts/journal-vouchers/j1');
    const own = await screen.findByRole('table', { name: 'Your ledgers' });
    expect(within(own).queryByText('Rent')).toBeNull();   // made by the app, not by the user
    await userEvent.click(within(own).getByRole('button', { name: "Edit Owner's capital" }));
    const form = screen.getByRole('form', { name: 'Ledger' });
    await userEvent.selectOptions(within(form).getByRole('combobox', { name: 'Group' }), 'Fixed Assets');
    await userEvent.click(within(form).getByRole('button', { name: 'Save ledger' }));
    expect(sent(fetch, 'PUT')).toEqual({ name: "Owner's capital", group: 'Fixed Assets' });
    await userEvent.click(await screen.findByRole('button', { name: "Delete Owner's capital" }));
    expect(await screen.findByRole('alert')).toHaveTextContent('use this ledger');
  });

  it('books a voucher only when both sides are equal', async () => {
    const { fetch } = renderScreen(one, ALL, [...routes, ['POST', '/api/journal-vouchers', voucher]], '/accounts/journal-vouchers/new');
    await screen.findByText('Rent', { selector: 'option' }).catch(() => undefined);
    const book = screen.getByRole('button', { name: 'Book voucher' });
    await userEvent.type(screen.getByLabelText('Narration'), 'Correction');
    await userEvent.type(screen.getByLabelText('Ledger 1'), 'rent');
    await userEvent.type(screen.getByLabelText('Debit 1'), '100');
    await userEvent.type(screen.getByLabelText('Ledger 2'), 'Nonsense');
    await userEvent.type(screen.getByLabelText('Credit 2'), '60');
    expect(screen.getByText(/₹40\.00 more on the credit side/)).toBeInTheDocument();
    expect(book).toBeDisabled();
    await userEvent.click(screen.getByRole('button', { name: 'Add line' }));
    expect(screen.getByLabelText('Credit 3')).toHaveValue(40);   // what was missing
    await userEvent.type(screen.getByLabelText('Ledger 3'), "Owner's capital");
    await userEvent.click(book);
    expect(await screen.findByRole('alert')).toHaveTextContent('no ledger called “Nonsense”');
    expect(calls(fetch).some((c) => c.startsWith('POST'))).toBe(false);
    await userEvent.clear(screen.getByLabelText('Ledger 2'));
    await userEvent.type(screen.getByLabelText('Ledger 2'), 'Difference in opening balances');
    await userEvent.click(book);
    expect(await screen.findByRole('heading', { name: /JV\/001/ })).toBeInTheDocument();
    expect(sent(fetch, 'POST')).toMatchObject({ narration: 'Correction', lines: [
      { ledger: 'expense:RENT', debit: 100, credit: 0 }, { ledger: 'opening-difference', debit: 0, credit: 60 }, { ledger: 'ledger:l1', debit: 0, credit: 40 }] });
  });

  it('adds a ledger on the way, into the first free line', async () => {
    renderScreen(one, ALL, [...routes, ['POST', '/api/journal-vouchers/ledgers', { key: 'ledger:l2', name: 'Machinery', group: 'Fixed Assets', ownId: 'l2' }]], '/accounts/journal-vouchers/new');
    await userEvent.click(await screen.findByRole('button', { name: 'New ledger' }));
    const form = screen.getByRole('form', { name: 'Ledger' });
    await userEvent.type(within(form).getByLabelText('Ledger name'), 'Machinery');
    await within(form).findByRole('option', { name: 'Fixed Assets' });
    await userEvent.selectOptions(within(form).getByRole('combobox', { name: 'Group' }), 'Fixed Assets');
    await userEvent.click(within(form).getByRole('button', { name: 'Save ledger' }));
    await vi.waitFor(() => expect(screen.getByLabelText('Ledger 1')).toHaveValue('Machinery'));
  });

  it('shows a voucher, cancels it and offers a copy', async () => {
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    renderScreen(one, ALL, [...routes, ['POST', '/api/journal-vouchers/j1/cancel', { ...voucher, status: 'Cancelled' }]], '/accounts/journal-vouchers/j1');
    expect(await screen.findByRole('link', { name: "Owner's capital" })).toHaveAttribute('href', '/accounts/ledger?ledger=ledger%3Al1');
    await userEvent.click(screen.getByRole('button', { name: 'Cancel voucher' }));
    expect(await screen.findByRole('status')).toHaveTextContent('Cancelled.');
    expect(screen.queryByRole('button', { name: 'Cancel voucher' })).toBeNull();
    await userEvent.click(screen.getByRole('link', { name: 'Copy' }));
    await vi.waitFor(() => expect(screen.getByLabelText('Ledger 2')).toHaveValue("Owner's capital"));
    expect(screen.getByLabelText('Debit 1')).toHaveValue(500);
  });

  it('a reader sees no buttons', async () => {
    renderScreen(one, [perm('journal-vouchers', 'VR')], routes, '/accounts/journal-vouchers/j1');
    expect(await screen.findByText("Owner's capital")).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Cancel voucher' })).toBeNull();
    expect(screen.queryByRole('link', { name: 'Copy' })).toBeNull();
    expect(screen.queryByRole('link', { name: "Owner's capital" })).toBeNull();   // may not open the ledger
  });
});
