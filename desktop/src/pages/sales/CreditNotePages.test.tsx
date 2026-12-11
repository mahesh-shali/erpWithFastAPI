import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Route as RouterRoute, Routes } from 'react-router-dom';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { CreditNote, CreditNoteSourceLine } from '../../api/client';
import { calls, mockApi, perm, renderScreen, type Route } from '../../test/utils';
import { CreditNotePage, CreditNotePrintPage, CreditNotesPage } from './CreditNotePages';

afterEach(() => vi.restoreAllMocks());

const body = (spy: ReturnType<typeof mockApi>, method: string, url: string) =>
  JSON.parse(String(spy.mock.calls.find(([u, i]) => String(u) === url && i?.method === method)![1]!.body));

const LOOKUPS: Route[] = [
  ['GET', '/api/sales/lookups/customers', [{ id: 'c1', name: 'Acme Traders', email: null, city: 'Pune', country: 'India', taxId: '27ABCDE1234F1Z5' }]],
  ['GET', '/api/stock/stores', [{ id: 's1', code: 'MAIN', name: 'Main Store', location: null, isDefault: true, isActive: true }]],
];
const sources: CreditNoteSourceLine[] = [
  { salesInvoiceLineId: 'il1', salesInvoiceId: 'i1', invoiceNumber: 'SI-00001', invoiceDate: '2026-11-22', productId: 'fg', sku: 'FG-1',
    productName: 'Valve', uom: 'NOS', quantity: 5, returnable: 5, rate: 500, discountPercent: 0, taxRate: 18, creditable: 2500 },
  { salesInvoiceLineId: 'il2', salesInvoiceId: 'i2', invoiceNumber: 'SI-00002', invoiceDate: '2026-11-23', productId: 'fg', sku: 'FG-1',
    productName: 'Valve', uom: 'NOS', quantity: 2, returnable: 2, rate: 500, discountPercent: 0, taxRate: 18, creditable: 1000 },
];
const note = (over: Partial<CreditNote> = {}): CreditNote => ({
  id: 'cn1', number: 'CN/001/2026-27', kind: 'Sales Return', status: 'Draft', customerId: 'c1', customerName: 'Acme Traders',
  customerState: 'Maharashtra', customerTaxId: '27ABCDE1234F1Z5', noteDate: '2026-11-25', storeId: 's1', store: 'Main Store',
  reason: 'Damaged in transit', remarks: null, subTotal: 1000, taxTotal: 180, roundOff: 0, grandTotal: 1180, isInterState: false,
  amountInWords: 'Rupees One Thousand One Hundred Eighty Only', createdBy: 'Demo Admin', createdAt: '', submittedAt: null, cancelledAt: null,
  lines: [{ id: 'l1', lineNo: 1, salesInvoiceLineId: 'il1', salesInvoiceId: 'i1', invoiceNumber: 'SI-00001', productId: 'fg', sku: 'FG-1',
    productName: 'Valve', uom: 'NOS', hsnCode: '8481', quantity: 2, rate: 500, discountPercent: 0, taxRate: 18, amount: 1000, taxAmount: 180 }],
  ...over,
});

function at(path: string, element: JSX.Element, route: string, rights: string, routes: Route[]) {
  return renderScreen(<Routes><RouterRoute path={path} element={element} /></Routes>,
    [perm('credit-notes', rights), perm('sales-invoices', 'VR')], [...LOOKUPS, ...routes], route);
}

describe('Credit note screens', () => {
  it('lists credit notes and filters by kind', async () => {
    const { fetch } = at('/sales/credit-notes', <CreditNotesPage />, '/sales/credit-notes', 'VRWUD', [
      ['GET', '/api/credit-notes*', { items: [{ id: 'cn1', number: 'CN/001/2026-27', kind: 'Sales Return', status: 'Submitted', noteDate: '2026-11-25',
        customerName: 'Acme Traders', reason: 'Damaged', lineCount: 1, grandTotal: 1180, createdAt: '' }], page: 1, pageSize: 25, total: 1 }],
    ]);
    const table = await screen.findByRole('table', { name: 'Credit notes' });
    expect(table).toHaveTextContent('CN/001/2026-27');
    expect(table).toHaveTextContent('₹1,180.00');
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Kind' }), 'Rate Difference');
    await waitFor(() => expect(calls(fetch)).toContain('GET /api/credit-notes?kind=Rate+Difference&page=1&pageSize=25'));
  });

  it('from an invoice: a sales return of everything still returnable on it, back into the default store', async () => {
    const { fetch } = at('/sales/credit-notes/:id', <CreditNotePage />, '/sales/credit-notes/new?customerId=c1&invoiceId=i1', 'VRWUD', [
      ['GET', '/api/credit-notes/creditable*', sources],
      ['POST', '/api/credit-notes', note()], ['GET', '/api/credit-notes/cn1', note()],
    ]);
    await waitFor(() => expect(screen.getByRole('spinbutton', { name: 'Quantity FG-1 SI-00001' })).toHaveValue(5));
    expect(screen.getByRole('spinbutton', { name: 'Quantity FG-1 SI-00002' })).toHaveValue(null);   // another invoice: not prefilled
    expect(screen.getByRole('combobox', { name: 'Return to store' })).toHaveValue('s1');
    await userEvent.clear(screen.getByRole('spinbutton', { name: 'Quantity FG-1 SI-00001' }));
    await userEvent.type(screen.getByRole('spinbutton', { name: 'Quantity FG-1 SI-00001' }), '2');
    expect(screen.getByRole('table', { name: 'Totals' })).toHaveTextContent('₹1,180.00');
    await userEvent.type(screen.getByRole('textbox', { name: 'Reason' }), 'Damaged in transit');
    await userEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByRole('status')).toHaveTextContent('Draft saved');
    expect(body(fetch, 'POST', '/api/credit-notes')).toMatchObject({
      customerId: 'c1', kind: 'Sales Return', storeId: 's1', reason: 'Damaged in transit',
      lines: [{ salesInvoiceLineId: 'il1', quantity: 2, rate: 500 }],
    });
  });

  it('a rate difference asks for the difference per unit and has no store', async () => {
    const { fetch } = at('/sales/credit-notes/:id', <CreditNotePage />, '/sales/credit-notes/new?kind=Rate%20Difference&customerId=c1&invoiceId=i1', 'VRWUD', [
      ['GET', '/api/credit-notes/creditable*', sources],
      ['POST', '/api/credit-notes', note({ kind: 'Rate Difference', storeId: null, store: null })],
      ['GET', '/api/credit-notes/cn1', note({ kind: 'Rate Difference', storeId: null, store: null })],
    ]);
    await waitFor(() => expect(screen.getByRole('spinbutton', { name: 'Quantity FG-1 SI-00001' })).toHaveValue(5));
    expect(screen.queryByRole('combobox', { name: 'Return to store' })).not.toBeInTheDocument();
    await userEvent.type(screen.getByRole('textbox', { name: 'Reason' }), 'Price revised');
    await userEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('FG-1: enter the difference per unit');
    await userEvent.type(screen.getByRole('spinbutton', { name: 'Difference FG-1 SI-00001' }), '20');
    expect(screen.getByRole('table', { name: 'Totals' })).toHaveTextContent('₹118.00');
    await userEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(calls(fetch)).toContain('POST /api/credit-notes'));
    expect(body(fetch, 'POST', '/api/credit-notes')).toMatchObject({ kind: 'Rate Difference', storeId: null, lines: [{ quantity: 5, rate: 20 }] });
  });

  it('submitting brings the goods back; a submitted note is read-only with Cancel, and links its invoice', async () => {
    const { fetch } = at('/sales/credit-notes/:id', <CreditNotePage />, '/sales/credit-notes/cn1', 'VRWUD', [
      ['GET', '/api/credit-notes/creditable*', sources], ['GET', '/api/credit-notes/cn1', note()],
      ['POST', '/api/credit-notes/cn1/submit', note({ status: 'Submitted' })],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Submit' }));
    expect(await screen.findByRole('status')).toHaveTextContent('goods are back in stock');
    expect(calls(fetch)).toContain('POST /api/credit-notes/cn1/submit');
    expect(screen.queryByRole('spinbutton', { name: /Quantity/ })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Cancel note' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'SI-00001' })).toHaveAttribute('href', '/sales/invoices/i1');
    expect(screen.getByRole('table', { name: 'Totals' })).toHaveTextContent('CGST');
  });

  it('without Delete there is no cancel; read-only users see no Submit', async () => {
    at('/sales/credit-notes/:id', <CreditNotePage />, '/sales/credit-notes/cn1', 'VR', [['GET', '/api/credit-notes/cn1', note({ status: 'Submitted' })]]);
    await screen.findByRole('heading', { name: /CN\/001\/2026-27/ });
    expect(screen.queryByRole('button', { name: 'Cancel note' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Submit' })).not.toBeInTheDocument();
  });

  it('prints a credit note with the invoice it is against and the GST split', async () => {
    const printSpy = vi.spyOn(window, 'print').mockImplementation(() => undefined);
    at('/sales/credit-notes/:id/print', <CreditNotePrintPage />, '/sales/credit-notes/cn1/print', 'VR', [
      ['GET', '/api/credit-notes/cn1', note({ status: 'Submitted' })],
      ['GET', '/api/company', { name: 'Maker Ltd', address: 'Chakan', state: 'Maharashtra', phone: null, email: null, taxId: '27AAACM0000A1Z1' }],
    ]);
    const doc = await screen.findByRole('article', { name: 'Credit note' });
    expect(doc).toHaveTextContent('Credit Note');
    expect(doc).toHaveTextContent('Against invoiceSI-00001');
    expect(doc).toHaveTextContent('Damaged in transit');
    expect(doc).not.toHaveTextContent('DRAFT');
    expect(within(doc).getByText('CGST')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Print' }));
    expect(printSpy).toHaveBeenCalled();
  });
});
