import { screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Route as RouterRoute, Routes } from 'react-router-dom';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { CustomerPo, ProformaInvoice } from '../../api/client';
import { calls, mockApi, perm, renderScreen, type Route } from '../../test/utils';
import { CustomerPoPage } from './CustomerPoPages';
import { ProformaInvoicePage, ProformaInvoicesPage, ProformaPrintPage } from './ProformaPages';

afterEach(() => vi.restoreAllMocks());

const body = (spy: ReturnType<typeof mockApi>, method: string, url: string) =>
  JSON.parse(String(spy.mock.calls.find(([u, i]) => String(u) === url && i?.method === method)![1]!.body));
const paged = <T,>(items: T[]) => ({ items, page: 1, pageSize: 25, total: items.length });

const po = (over: Partial<CustomerPo> = {}): CustomerPo => ({
  id: 'po1', number: 'CPO-00001', customerId: 'c1', customerName: 'Acme Traders', customerPoNo: 'ACME/77', poDate: '2026-12-01',
  deliveryDate: null, status: 'Confirmed', approvalStatus: 'Authorized', approvedBy: 'Demo Admin', approvedAt: '2026-12-01T10:00:00Z',
  approvalRemarks: null, remarks: null, subTotal: 5000, taxTotal: 900, grandTotal: 5900, createdAt: '', confirmedAt: '', completedAt: null,
  cancelledAt: null,
  lines: [{ id: 'l1', lineNo: 1, productId: 'fg', sku: 'FG-1', productName: 'Valve', uom: 'NOS', hsnCode: '8481', quantity: 10, rate: 500,
    taxRate: 18, amount: 5000, taxAmount: 900, producedQty: 0, invoicedQty: 2, toProduce: 10, toInvoice: 8, inStock: 0,
    dispatchedQty: 2, toDispatch: 8 }],
  workOrders: [], invoices: [], ...over,
});

const proforma = (over: Partial<ProformaInvoice> = {}): ProformaInvoice => ({
  id: 'pi1', number: 'PI/001/2026-27', status: 'Draft', proformaDate: '2026-12-02', validUntil: '2026-12-20', isExpired: false,
  customerPoId: 'po1', customerPoNumber: 'CPO-00001', customerPoNo: 'ACME/77', customerId: 'c1', customerName: 'Acme Traders',
  billingName: 'Acme Traders', billingAddress: 'Plot 4, MIDC\nPune 411019', billingTaxId: '27ABCDE1234F1Z5', billingState: 'Maharashtra',
  paymentTerms: '30% advance', remarks: null, subTotal: 4000, taxTotal: 720, roundOff: 0, grandTotal: 4720, advancePercent: 30,
  advanceAmount: 1416, isInterState: false, amountInWords: 'Rupees Four Thousand Seven Hundred Twenty Only',
  taxSummary: [{ taxRate: 18, taxable: 4000, tax: 720 }],
  company: { name: 'Demo Corp', address: 'Pune', state: 'Maharashtra', phone: null, email: null, taxId: '27AAAAA0000A1Z5' },
  createdBy: 'Demo Manager', createdAt: '', submittedAt: null, cancelledAt: null,
  lines: [{ lineNo: 1, customerPoLineId: 'l1', productId: 'fg', sku: 'FG-1', productName: 'Valve', uom: 'NOS', hsnCode: '8481', quantity: 8,
    rate: 500, taxRate: 18, amount: 4000, taxAmount: 720, total: 4720, toInvoice: 8 }],
  ...over,
});

function at(route: string, pages: ReturnType<typeof perm>[], routes: Route[]) {
  return renderScreen(<Routes>
    <RouterRoute path="/sales/proforma-invoices/:id" element={<ProformaInvoicePage />} />
    <RouterRoute path="/sales/proforma-invoices/:id/print" element={<ProformaPrintPage />} />
    <RouterRoute path="/sales/customer-po/:id" element={<CustomerPoPage />} />
  </Routes>, pages, routes, route);
}

describe('Proforma invoices', () => {
  it('lists them with advance and expiry, and filters issued ones', async () => {
    const { fetch } = renderScreen(<ProformaInvoicesPage />, [perm('proforma-invoices', 'VRW')], [['GET', '/api/proforma-invoices*', paged([{
      id: 'pi1', number: 'PI/001/2026-27', status: 'Submitted', proformaDate: '2026-11-01', validUntil: '2026-11-15', isExpired: true,
      customerPoNumber: 'CPO-00001', customerName: 'Acme Traders', grandTotal: 4720, advanceAmount: 1416, createdAt: '' }])]]);
    const row = (await screen.findByRole('link', { name: 'PI/001/2026-27' })).closest('tr')!;
    expect(row).toHaveTextContent('Issued');
    expect(row).toHaveTextContent('Expired');
    expect(row).toHaveTextContent('₹1,416.00');
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Status' }), 'Issued');
    expect(calls(fetch)).toContain('GET /api/proforma-invoices?status=Submitted&page=1&pageSize=25');
  });

  it('from a P.O.: offers what is still to invoice at the P.O. rate, totals with GST and the advance', async () => {
    const { fetch } = at('/sales/proforma-invoices/new?poId=po1', [perm('proforma-invoices', 'VRWU')], [
      ['GET', '/api/sales/lookups/open-pos', [{ id: 'po1', number: 'CPO-00001', status: 'Confirmed', date: '2026-12-01', amount: 5900, detail: 'Acme Traders · ACME/77' }]],
      ['GET', '/api/customer-pos/po1', po()],
      ['POST', '/api/proforma-invoices', proforma()], ['GET', '/api/proforma-invoices/pi1', proforma()],
    ]);
    const qty = await screen.findByRole('spinbutton', { name: 'Quantity line 1' });
    expect(qty).toHaveValue(8);
    expect(screen.getByRole('table', { name: 'Totals' })).toHaveTextContent('₹4,720.00');
    await userEvent.clear(screen.getByRole('spinbutton', { name: 'Advance %' }));
    await userEvent.type(screen.getByRole('spinbutton', { name: 'Advance %' }), '30');
    expect(screen.getByRole('table', { name: 'Totals' })).toHaveTextContent('₹1,416.00');
    await userEvent.type(screen.getByLabelText('Payment terms'), '30% advance');
    await userEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByRole('status')).toHaveTextContent('Issue it');
    expect(body(fetch, 'POST', '/api/proforma-invoices')).toMatchObject({
      customerPoId: 'po1', advancePercent: 30, paymentTerms: '30% advance', lines: [{ customerPoLineId: 'l1', quantity: 8 }],
    });
  });

  it('issuing makes it read-only with Print and Cancel', async () => {
    const { fetch } = at('/sales/proforma-invoices/pi1', [perm('proforma-invoices', 'VRWUD'), perm('customer-pos', 'VR')], [
      ['GET', '/api/proforma-invoices/pi1', proforma()], ['GET', '/api/customer-pos/po1', po()],
      ['POST', '/api/proforma-invoices/pi1/submit', proforma({ status: 'Submitted', submittedAt: '2026-12-02T10:00:00Z' })],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Issue' }));
    expect(await screen.findByRole('status')).toHaveTextContent('Issued');
    expect(calls(fetch)).toContain('POST /api/proforma-invoices/pi1/submit');
    expect(screen.getByRole('button', { name: 'Cancel proforma' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Save draft' })).toBeNull();
    expect(screen.getByRole('link', { name: 'Print' })).toHaveAttribute('href', '/sales/proforma-invoices/pi1/print');
    expect(screen.getByRole('link', { name: 'CPO-00001' })).toHaveAttribute('href', '/sales/customer-po/po1');
  });

  it('prints a proforma (not a tax invoice) with the advance and a CGST/SGST split', async () => {
    at('/sales/proforma-invoices/pi1/print', [perm('proforma-invoices', 'VR')], [
      ['GET', '/api/proforma-invoices/pi1', proforma({ status: 'Submitted' })],
    ]);
    const doc = await screen.findByRole('article', { name: 'Proforma invoice' });
    expect(doc).toHaveTextContent('Proforma Invoice');
    expect(doc).toHaveTextContent('Advance payable: ₹1,416.00');
    expect(doc).toHaveTextContent('not a tax invoice');
    expect(screen.getByRole('table', { name: 'Tax summary' })).toHaveTextContent('₹360.00');
    expect(doc).not.toHaveTextContent('DRAFT');
  });

  it('a confirmed P.O. offers a proforma invoice and lists its proformas', async () => {
    at('/sales/customer-po/po1', [perm('customer-pos', 'VRWU'), perm('proforma-invoices', 'VRW')], [
      ['GET', '/api/customer-pos/po1', po({ proformaInvoices: [{ id: 'pi1', number: 'PI/001/2026-27', status: 'Submitted', date: '2026-12-02', amount: 4720, detail: null }] })],
      ['GET', '/api/checklists*', []],
    ]);
    expect(await screen.findByRole('link', { name: 'Proforma invoice' })).toHaveAttribute('href', '/sales/proforma-invoices/new?poId=po1');
    expect(screen.getByRole('link', { name: 'PI/001/2026-27' })).toHaveAttribute('href', '/sales/proforma-invoices/pi1');
  });
});
