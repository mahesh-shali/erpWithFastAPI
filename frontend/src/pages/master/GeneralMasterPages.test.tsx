import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Route, Routes } from 'react-router-dom';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { Machine, Process, RejectionReason, StandardTerm } from '../../api/client';
import { calls, jsonResponse, perm, renderScreen } from '../../test/utils';
import { CustomersPage } from '../DataPages';
import { MachinesPage } from '../maintenance/MachinesPage';
import { QuotationPage } from '../sales/QuotationPages';
import { RejectionReasonsPage, TermsPage } from './GeneralMasterPages';

afterEach(() => vi.restoreAllMocks());

const turn: Process = { id: 'p1', code: 'TURN', name: 'CNC turning', kind: 'In-house', hourlyRate: 650, description: null, isActive: true, bomCount: 0 };
const lathe: Machine = {
  id: 'mc1', code: 'CNC-01', name: 'CNC lathe', processId: 'p9', process: 'OLD', make: 'Ace', model: 'LT-2', serialNo: 'SN42', capacity: null,
  location: 'Bay 1', installedOn: '2022-04-01', remarks: null, isActive: true,
};
const rust: RejectionReason = { id: 'r1', name: 'Rust', isActive: true };
const pay: StandardTerm = { id: 't1', kind: 'Payment', text: '30 days from invoice', isActive: true };
const body = (spy: ReturnType<typeof renderScreen>['fetch'], method: string, url: string) =>
  JSON.parse(String(spy.mock.calls.find(([u, i]) => String(u) === url && i?.method === method)![1]!.body));
const options = (id: string) => [...document.querySelectorAll(`#${id} option`)].map((o) => o.getAttribute('value'));

describe('Maintenance › Machine Register', () => {
  it('lists machines and adds one with its process; the number is upper-cased and blanks are null', async () => {
    const { fetch } = renderScreen(<MachinesPage />, [perm('machines', 'VRWUD')], [
      ['GET', '/api/machines', [lathe]], ['GET', '/api/processes?activeOnly=true', [turn]], ['POST', '/api/machines', { ...lathe, id: 'mc2' }],
    ]);
    const row = (await screen.findByText('CNC-01')).closest('tr')!;
    expect(row).toHaveTextContent('Ace LT-2');
    expect(within(row).getByRole('button', { name: 'Delete' })).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Add machine' }));
    const form = screen.getByRole('form', { name: 'Add machine' });
    await userEvent.type(within(form).getByRole('textbox', { name: 'Machine no.' }), 'cnc-02');
    await userEvent.type(within(form).getByRole('textbox', { name: 'Name' }), 'New lathe');
    await userEvent.selectOptions(within(form).getByRole('combobox', { name: 'Process' }), 'p1');
    await userEvent.click(within(form).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(calls(fetch)).toContain('POST /api/machines'));
    expect(body(fetch, 'POST', '/api/machines')).toEqual({
      code: 'CNC-02', name: 'New lathe', processId: 'p1', make: null, model: null, serialNo: null, capacity: null, location: null,
      installedOn: null, remarks: null, isActive: true,
    });
  });

  it('keeps an inactive process when editing, and shows the server error', async () => {
    const { fetch } = renderScreen(<MachinesPage />, [perm('machines', 'VRWU')], [
      ['GET', '/api/machines', [lathe]], ['GET', '/api/processes?activeOnly=true', [turn]],
      ['PUT', '/api/machines/mc1', jsonResponse({ detail: 'Machine CNC-01 already exists.' }, 409)],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Edit' }));
    expect(screen.queryByRole('button', { name: 'Delete' })).not.toBeInTheDocument();
    expect(screen.getByRole('combobox', { name: 'Process' })).toHaveDisplayValue('OLD · inactive');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('already exists');
    expect(body(fetch, 'PUT', '/api/machines/mc1')).toMatchObject({ processId: 'p9', installedOn: '2022-04-01' });
  });
});

describe('Master › Rejection Reasons and Terms & Conditions', () => {
  it('adds a reason', async () => {
    const { fetch } = renderScreen(<RejectionReasonsPage />, [perm('rejection-reasons', 'VRW')], [
      ['GET', '/api/rejection-reasons', [rust]], ['POST', '/api/rejection-reasons', rust],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Add reason' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Reason' }), ' Dents ');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(calls(fetch)).toContain('POST /api/rejection-reasons'));
    expect(body(fetch, 'POST', '/api/rejection-reasons')).toEqual({ name: 'Dents', isActive: true });
  });

  it('read-only users see the list only', async () => {
    renderScreen(<RejectionReasonsPage />, [perm('rejection-reasons', 'VR')], [['GET', '/api/rejection-reasons', [rust]]]);
    await screen.findByText('Rust');
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
  });

  it('adds a delivery term and deletes one', async () => {
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    const { fetch } = renderScreen(<TermsPage />, [perm('terms', 'VRWUD')], [
      ['GET', '/api/terms', [pay]], ['POST', '/api/terms', pay], ['DELETE', '/api/terms/t1', undefined],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Add term' }));
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'For' }), 'Delivery');
    await userEvent.type(screen.getByRole('textbox', { name: 'Term' }), 'Ex-works');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(calls(fetch)).toContain('POST /api/terms'));
    expect(body(fetch, 'POST', '/api/terms')).toEqual({ kind: 'Delivery', text: 'Ex-works', isActive: true });
    await userEvent.click(await screen.findByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(calls(fetch)).toContain('DELETE /api/terms/t1'));
  });
});

describe('Suggestions on documents and addresses', () => {
  it('a quotation suggests the active terms of each kind', async () => {
    renderScreen(<Routes><Route path="/sales/quotations/:id" element={<QuotationPage />} /></Routes>, [perm('quotations', 'VRW')], [
      ['GET', '/api/terms?kind=Payment&activeOnly=true', [pay]],
      ['GET', '/api/terms?kind=Delivery&activeOnly=true', [{ ...pay, id: 't2', kind: 'Delivery', text: 'Ex-works' }]],
      ['GET', '/api/*', []],
    ], '/sales/quotations/new');
    expect(await screen.findByLabelText('Payment terms')).toHaveAttribute('list', 'payment-terms-list');
    await waitFor(() => expect(options('payment-terms-list')).toEqual(['30 days from invoice']));
    await waitFor(() => expect(options('delivery-terms-list')).toEqual(['Ex-works']));
  });

  it("a customer's State suggests the GST states", async () => {
    renderScreen(<CustomersPage />, [perm('customers', 'VRW')], [['GET', '/api/customers*', { items: [], page: 1, pageSize: 25, total: 0 }]]);
    await userEvent.click(await screen.findByRole('button', { name: /Add customer/ }));
    expect(screen.getByLabelText('State')).toHaveAttribute('list', 'indian-state-list');
    expect(options('indian-state-list')).toHaveLength(36);
  });
});
