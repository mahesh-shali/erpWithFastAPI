import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { Currency } from '../../api/client';
import { calls, jsonResponse, perm, renderScreen } from '../../test/utils';
import { CurrenciesPage } from './CurrenciesPage';

afterEach(() => vi.restoreAllMocks());

const usd: Currency = { id: 'u1', code: 'USD', name: 'US Dollar', symbol: '$', isActive: true, latestRate: 83.25, latestRateDate: '2026-11-20' };
const body = (spy: ReturnType<typeof renderScreen>['fetch'], method: string, url: string) =>
  JSON.parse(String(spy.mock.calls.find(([u, i]) => String(u) === url && i?.method === method)![1]!.body));

describe('Master › Currencies screen', () => {
  it('lists currencies with today\'s rate and adds one, upper-casing the code', async () => {
    const { fetch } = renderScreen(<CurrenciesPage />, [perm('currencies', 'VRWUD')], [
      ['GET', '/api/currencies', [usd]],
      ['POST', '/api/currencies', { ...usd, id: 'e1', code: 'EUR', name: 'Euro', latestRate: null, latestRateDate: null }],
    ]);
    const table = await screen.findByRole('table', { name: 'Currencies' });
    expect(table).toHaveTextContent('USD');
    expect(table).toHaveTextContent('83.25');
    await userEvent.click(screen.getByRole('button', { name: 'Add currency' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Code' }), 'eur');
    await userEvent.type(screen.getByRole('textbox', { name: 'Name' }), 'Euro');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(calls(fetch)).toContain('POST /api/currencies'));
    expect(body(fetch, 'POST', '/api/currencies')).toEqual({ code: 'EUR', name: 'Euro', symbol: null, isActive: true });
  });

  it('enters a rate for a date and shows the history', async () => {
    const { fetch } = renderScreen(<CurrenciesPage />, [perm('currencies', 'VRWUD')], [
      ['GET', '/api/currencies', [usd]],
      ['GET', '/api/currencies/u1/rates', [{ id: 'r1', rateDate: '2026-11-20', rate: 83.25 }]],
      ['POST', '/api/currencies/u1/rates', { id: 'r2', rateDate: '2026-11-21', rate: 83.5 }],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Rates' }));
    const history = await screen.findByRole('table', { name: 'USD rate history' });
    expect(history).toHaveTextContent('83.25');
    const panel = screen.getByRole('region', { name: 'USD rates' });
    await userEvent.clear(within(panel).getByLabelText('Date'));
    await userEvent.type(within(panel).getByLabelText('Date'), '2026-11-21');
    await userEvent.type(within(panel).getByRole('spinbutton', { name: 'Rate' }), '83.5');
    await userEvent.click(within(panel).getByRole('button', { name: 'Save rate' }));
    await waitFor(() => expect(calls(fetch)).toContain('POST /api/currencies/u1/rates'));
    expect(body(fetch, 'POST', '/api/currencies/u1/rates')).toEqual({ rateDate: '2026-11-21', rate: 83.5 });
  });

  it('read-only users see rates but cannot add, edit or delete', async () => {
    renderScreen(<CurrenciesPage />, [perm('currencies', 'VR')], [
      ['GET', '/api/currencies', [usd]], ['GET', '/api/currencies/u1/rates', []],
    ]);
    await screen.findByRole('table', { name: 'Currencies' });
    expect(screen.queryByRole('button', { name: 'Add currency' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Edit' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Delete' })).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Rates' }));
    expect(await screen.findByText('No rates yet.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Save rate' })).not.toBeInTheDocument();
  });

  it('a refused delete shows the reason', async () => {
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    renderScreen(<CurrenciesPage />, [perm('currencies', 'VRWUD')], [
      ['GET', '/api/currencies', [usd]],
      ['DELETE', '/api/currencies/u1', jsonResponse({ title: 'USD is used on invoices and can\'t be deleted.' }, 409)],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Delete' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('used on invoices');
  });
});
