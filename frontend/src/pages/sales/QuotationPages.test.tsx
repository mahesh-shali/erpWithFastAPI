import { screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Route as RouterRoute, Routes } from 'react-router-dom';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { Quotation } from '../../api/client';
import { calls, mockApi, perm, renderScreen, type Route } from '../../test/utils';
import { CustomerPoPage } from './CustomerPoPages';
import { QuotationPage, QuotationsPage } from './QuotationPages';

afterEach(() => vi.restoreAllMocks());

const body = (spy: ReturnType<typeof mockApi>, method: string, url: string) =>
  JSON.parse(String(spy.mock.calls.find(([u, i]) => String(u) === url && i?.method === method)![1]!.body));
const paged = <T,>(items: T[]) => ({ items, page: 1, pageSize: 25, total: items.length });

const customers = [{ id: 'c1', name: 'Acme Traders', city: 'Pune' }];
const items = [{ id: 'fg', sku: 'FG-1', name: 'Valve', uom: 'NOS', stockQuantity: 2, unitPrice: 500, itemType: 'Finished Good', taxRate: 18, hsnCode: '8481' }];
const LOOKUPS: Route[] = [['GET', '/api/sales/lookups/customers', customers], ['GET', '/api/stock/items', items]];

const quotation = (over: Partial<Quotation> = {}): Quotation => ({
  id: 'q1', number: 'QT/001/2026-27', customerId: 'c1', customerName: 'Acme Traders', quoteDate: '2026-12-01', validUntil: '2026-12-31',
  enquiryRef: 'RFQ-9', paymentTerms: '30 days', deliveryTerms: 'Ex works', remarks: null, status: 'Open', lostReason: null,
  approvalStatus: 'Pending', approvedBy: null, approvedAt: null, approvalRemarks: null, subTotal: 4500, taxTotal: 810, grandTotal: 5310,
  isExpired: false, createdBy: 'Demo Manager', createdAt: '', closedAt: null,
  lines: [{ id: 'ql1', lineNo: 1, productId: 'fg', sku: 'FG-1', productName: 'Valve', uom: 'NOS', hsnCode: '8481', quantity: 10, rate: 450,
    taxRate: 18, amount: 4500, taxAmount: 810 }],
  customerPos: [], ...over,
});

const savedPo = {
  id: 'po1', number: 'CPO-00001', customerId: 'c1', customerName: 'Acme Traders', customerPoNo: 'ACME/77', poDate: '2026-12-02',
  deliveryDate: null, status: 'Draft', approvalStatus: 'Pending', approvedBy: null, approvedAt: null, approvalRemarks: null, remarks: null,
  subTotal: 4500, taxTotal: 810, grandTotal: 5310, createdAt: '', confirmedAt: null, completedAt: null, cancelledAt: null, lines: [],
  workOrders: [], invoices: [], quotationId: 'q1', quotationNumber: 'QT/001/2026-27',
};

function at(route: string, pages: ReturnType<typeof perm>[], routes: Route[]) {
  return renderScreen(<Routes>
    <RouterRoute path="/sales/quotations/:id" element={<QuotationPage />} />
    <RouterRoute path="/sales/customer-po/:id" element={<CustomerPoPage />} />
  </Routes>, pages, [...LOOKUPS, ...routes], route);
}

describe('Quotations list', () => {
  it('lists quotations with approval, status and expiry, and filters', async () => {
    const { fetch } = renderScreen(<QuotationsPage />, [perm('quotations', 'VRW')], [['GET', '/api/quotations*', paged([{
      id: 'q1', number: 'QT/001/2026-27', customerName: 'Acme Traders', quoteDate: '2026-11-01', validUntil: '2026-11-30', enquiryRef: 'RFQ-9',
      status: 'Open', approvalStatus: 'Authorized', isExpired: true, lineCount: 1, grandTotal: 5310, createdAt: '' }])]]);
    const row = (await screen.findByRole('link', { name: 'QT/001/2026-27' })).closest('tr')!;
    expect(row).toHaveTextContent('RFQ-9');
    expect(row).toHaveTextContent('Expired');
    expect(row).toHaveTextContent('₹5,310.00');
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Status' }), 'Won');
    expect(calls(fetch)).toContain('GET /api/quotations?status=Won&page=1&pageSize=25');
    expect(screen.getByRole('link', { name: 'New quotation' })).toHaveAttribute('href', '/sales/quotations/new');
  });
});

describe('Quotation form', () => {
  it('creates a quotation with the item price and GST filled in; it then waits for authorisation', async () => {
    const { fetch } = at('/sales/quotations/new', [perm('quotations', 'VRWUD')], [
      ['POST', '/api/quotations', quotation()], ['GET', '/api/quotations/q1', quotation()],
    ]);
    await screen.findByRole('option', { name: 'FG-1 · Valve' });
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Customer' }), 'c1');
    await userEvent.type(screen.getByLabelText('Enquiry ref.'), 'RFQ-9');
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Item 1' }), 'fg');
    expect(screen.getByRole('spinbutton', { name: 'Rate 1' })).toHaveValue(500);
    await userEvent.clear(screen.getByRole('spinbutton', { name: 'Quantity 1' }));
    await userEvent.type(screen.getByRole('spinbutton', { name: 'Quantity 1' }), '10');
    expect(screen.getByRole('table', { name: 'Items' })).toHaveTextContent('₹5,900.00');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByRole('status')).toHaveTextContent('waits for authorisation');
    expect(body(fetch, 'POST', '/api/quotations')).toMatchObject({
      customerId: 'c1', enquiryRef: 'RFQ-9', lines: [{ productId: 'fg', quantity: 10, rate: 500, taxRate: 18 }],
    });
    expect(screen.getByText(/Waiting for authorisation/)).toBeInTheDocument();
  });

  it('an approver authorizes it here, then it can become a customer P.O.', async () => {
    let current = quotation();
    const { fetch } = at('/sales/quotations/q1', [perm('quotations', 'VRWUD'), perm('authorisation', 'VRU'), perm('customer-pos', 'VRW')], [
      ['GET', '/api/quotations/q1', () => current],
      ['POST', '/api/approvals/quotation/q1/approve', () => {
        current = quotation({ approvalStatus: 'Authorized', approvedBy: 'Demo Admin', approvedAt: '2026-12-02T10:00:00Z' });
        return { type: 'quotation', id: 'q1', number: 'QT/001/2026-27', approvalStatus: 'Authorized' };
      }],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Authorize' }));
    expect(await screen.findByRole('status')).toHaveTextContent('Authorized');
    expect(calls(fetch)).toContain('POST /api/approvals/quotation/q1/approve');
    expect(screen.getByRole('link', { name: 'Make customer P.O.' })).toHaveAttribute('href', '/sales/customer-po/new?quotationId=q1');
    expect(screen.queryByRole('button', { name: 'Save' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Delete' })).toBeNull();
  });

  it('marking it lost asks why', async () => {
    const { fetch } = at('/sales/quotations/q1', [perm('quotations', 'VRWU')], [
      ['GET', '/api/quotations/q1', quotation({ approvalStatus: 'Authorized' })],
      ['POST', '/api/quotations/q1/lost', quotation({ approvalStatus: 'Authorized', status: 'Lost', lostReason: 'Price' })],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Mark lost' }));
    await userEvent.type(screen.getByLabelText('Why was it lost?'), 'Price');
    await userEvent.click(screen.getAllByRole('button', { name: 'Mark lost' }).at(-1)!);
    expect(await screen.findByRole('note')).toHaveTextContent('Lost: Price');
    expect(body(fetch, 'POST', '/api/quotations/q1/lost')).toEqual({ reason: 'Price' });
  });

  it('a customer P.O. made from it is filled in from the quotation and refers to it', async () => {
    const { fetch } = at('/sales/customer-po/new?quotationId=q1', [perm('customer-pos', 'VRWU'), perm('quotations', 'VR')], [
      ['GET', '/api/quotations/q1', quotation({ approvalStatus: 'Authorized' })],
      ['POST', '/api/customer-pos', savedPo], ['GET', '/api/customer-pos/po1', savedPo],
    ]);
    expect(await screen.findByRole('link', { name: 'QT/001/2026-27' })).toHaveAttribute('href', '/sales/quotations/q1');
    await screen.findByRole('option', { name: 'FG-1 · Valve' });
    expect(screen.getByRole('combobox', { name: 'Customer' })).toHaveValue('c1');
    expect(screen.getByRole('spinbutton', { name: 'Rate 1' })).toHaveValue(450);
    await userEvent.type(screen.getByLabelText('Customer P.O. no.'), 'ACME/77');
    await userEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await vi.waitFor(() => expect(calls(fetch)).toContain('POST /api/customer-pos'));
    expect(body(fetch, 'POST', '/api/customer-pos')).toMatchObject({
      customerId: 'c1', customerPoNo: 'ACME/77', quotationId: 'q1', lines: [{ productId: 'fg', quantity: 10, rate: 450, taxRate: 18 }],
    });
  });
});
