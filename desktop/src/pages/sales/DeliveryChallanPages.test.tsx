import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Route as RouterRoute, Routes } from 'react-router-dom';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { CustomerPo, DeliveryChallan, SalesInvoice } from '../../api/client';
import { calls, mockApi, perm, renderScreen, type Route } from '../../test/utils';
import { CustomerPoPage } from './CustomerPoPages';
import { DeliveryChallanPage, DeliveryChallansPage } from './DeliveryChallanPages';
import { SalesInvoicePage } from './InvoicePages';

afterEach(() => vi.restoreAllMocks());

const body = (spy: ReturnType<typeof mockApi>, method: string, url: string) =>
  JSON.parse(String(spy.mock.calls.find(([u, i]) => String(u) === url && i?.method === method)![1]!.body));
const paged = <T,>(items: T[]) => ({ items, page: 1, pageSize: 25, total: items.length });

const stores = [{ id: 's1', code: 'MAIN', name: 'Main Store', location: null, isDefault: true, isActive: true }];
const customers = [{ id: 'c1', name: 'Acme Traders', city: 'Pune', paymentTermsDays: 30 }];
const items = [{ id: 'fg', sku: 'FG-1', name: 'Valve', uom: 'NOS', stockQuantity: 20, unitPrice: 500, itemType: 'Finished Good', taxRate: 18, hsnCode: '8481' }];
const LOOKUPS: Route[] = [
  ['GET', '/api/stock/stores', stores], ['GET', '/api/sales/lookups/customers', customers], ['GET', '/api/stock/items', items],
  ['GET', '/api/sales/lookups/open-pos*', [{ id: 'po1', number: 'CPO-00001', status: 'Confirmed', date: '2026-11-20', amount: 5900, detail: 'Acme Traders · ACME/77' }]],
];

const po = (over: Partial<CustomerPo> = {}): CustomerPo => ({
  id: 'po1', number: 'CPO-00001', customerId: 'c1', customerName: 'Acme Traders', customerPoNo: 'ACME/77', poDate: '2026-11-20',
  deliveryDate: null, status: 'Confirmed', approvalStatus: 'Authorized', approvedBy: 'Demo Admin', approvedAt: null, approvalRemarks: null,
  remarks: null, subTotal: 5000, taxTotal: 900, grandTotal: 5900, createdAt: '', confirmedAt: '', completedAt: null, cancelledAt: null,
  lines: [{ id: 'l1', lineNo: 1, productId: 'fg', sku: 'FG-1', productName: 'Valve', uom: 'NOS', hsnCode: '8481', quantity: 10, rate: 500,
    taxRate: 18, amount: 5000, taxAmount: 900, producedQty: 10, invoicedQty: 2, toProduce: 0, toInvoice: 8, inStock: 12,
    dispatchedQty: 4, toDispatch: 6 }],
  workOrders: [], invoices: [], deliveryChallans: [], ...over,
});

const dc = (over: Partial<DeliveryChallan> = {}): DeliveryChallan => ({
  id: 'd1', number: 'DC/001/2026-27', status: 'Draft', customerPoId: 'po1', poNumber: 'CPO-00001', customerPoRef: 'ACME/77',
  customerId: 'c1', customerName: 'Acme Traders', storeId: 's1', storeName: 'Main Store', challanDate: '2026-12-09', vehicleNo: 'MH12 AB 1234',
  transporter: 'Fast Roadways', shippingAddress: null, remarks: null, totalQty: 6, toInvoice: 0, totalValue: 0, createdBy: 'Demo Admin',
  createdAt: '', submittedAt: null, cancelledAt: null,
  lines: [{ id: 'dl1', lineNo: 1, customerPoLineId: 'l1', productId: 'fg', sku: 'FG-1', productName: 'Valve', uom: 'NOS', hsnCode: '8481',
    quantity: 6, inStore: 12, costRate: 0, invoicedQty: 0, toInvoice: 0, rate: 500, taxRate: 18 }],
  invoices: [], ...over,
});
const submitted = (over: Partial<DeliveryChallan> = {}) => dc({
  status: 'Submitted', totalValue: 720, toInvoice: 6, submittedAt: '2026-12-09T10:00:00Z',
  lines: [{ ...dc().lines[0], costRate: 120, toInvoice: 6 }], ...over,
});

const invoice = (over: Partial<SalesInvoice> = {}): SalesInvoice => ({
  id: 'i1', number: 'SI-00001', status: 'Draft', invoiceDate: '2026-12-09', dueDate: '2027-01-08', customerId: 'c1', customerName: 'Acme Traders',
  customerPoId: 'po1', customerPoNumber: 'CPO-00001', customerPoRef: 'ACME/77', storeId: 's1', store: 'Main Store', billingName: 'Acme Traders',
  billingAddress: null, billingTaxId: null, billingState: null, shippingAddress: null, remarks: null, subTotal: 3000, discountTotal: 0,
  taxTotal: 540, roundOff: 0, grandTotal: 3540, costOfGoods: 0, interState: false, amountInWords: 'Rupees Three Thousand Five Hundred Forty Only',
  taxSummary: [], createdAt: '', submittedAt: null, cancelledAt: null, deliveryChallanId: 'd1', deliveryChallanNumber: 'DC/001/2026-27',
  lines: [{ lineNo: 1, productId: 'fg', sku: 'FG-1', productName: 'Valve', uom: 'NOS', hsnCode: '8481', customerPoLineId: 'l1', quantity: 6,
    rate: 500, discountPercent: 0, amount: 3000, taxRate: 18, taxAmount: 540, total: 3540, costRate: 0, inStock: 12, deliveryChallanLineId: 'dl1' }],
  ...over,
});

function at(route: string, pages: ReturnType<typeof perm>[], routes: Route[]) {
  return renderScreen(<Routes>
    <RouterRoute path="/sales/delivery-challans/:id" element={<DeliveryChallanPage />} />
    <RouterRoute path="/sales/customer-po/:id" element={<CustomerPoPage />} />
    <RouterRoute path="/sales/invoices/:id" element={<SalesInvoicePage />} />
  </Routes>, pages, [...LOOKUPS, ...routes], route);
}

describe('Delivery challans list', () => {
  it('lists challans with what is left to invoice, and filters', async () => {
    const { fetch } = renderScreen(<DeliveryChallansPage />, [perm('delivery-challans', 'VRW')], [['GET', '/api/delivery-challans*', paged([{
      id: 'd1', number: 'DC/001/2026-27', status: 'Submitted', challanDate: '2026-12-09', poNumber: 'CPO-00001', customerName: 'Acme Traders',
      storeName: 'Main Store', totalQty: 6, toInvoice: 2, totalValue: 720, createdAt: '' }])]]);
    const row = (await screen.findByRole('link', { name: 'DC/001/2026-27' })).closest('tr')!;
    expect(row).toHaveTextContent('CPO-00001');
    expect(row).toHaveTextContent('₹720.00');
    await userEvent.click(screen.getByRole('checkbox', { name: 'Not yet invoiced' }));
    expect(calls(fetch)).toContain('GET /api/delivery-challans?toInvoice=true&page=1&pageSize=100');
    expect(screen.getByRole('link', { name: 'New challan' })).toHaveAttribute('href', '/sales/delivery-challans/new');
  });
});

describe('Delivery challan form', () => {
  it('from a P.O.: offers what is left to dispatch and saves a draft', async () => {
    const { fetch } = at('/sales/delivery-challans/new?poId=po1', [perm('delivery-challans', 'VRWU')], [
      ['GET', '/api/customer-pos/po1', po()], ['POST', '/api/delivery-challans', dc()], ['GET', '/api/delivery-challans/d1', dc()],
    ]);
    await waitFor(() => expect(screen.getByRole('spinbutton', { name: 'Dispatch line 1' })).toHaveValue(6));
    expect(screen.getByRole('table', { name: 'Goods' })).toHaveTextContent('Valve');
    await userEvent.type(screen.getByLabelText('Vehicle no.'), 'MH12 AB 1234');
    await userEvent.type(screen.getByLabelText('Transporter'), 'Fast Roadways');
    await userEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByRole('button', { name: 'Submit' })).toBeInTheDocument();
    expect(body(fetch, 'POST', '/api/delivery-challans')).toMatchObject({
      customerPoId: 'po1', storeId: 's1', vehicleNo: 'MH12 AB 1234', transporter: 'Fast Roadways', lines: [{ customerPoLineId: 'l1', quantity: 6 }],
    });
  });

  it('a submitted challan shows its cost, links to invoicing, and can be cancelled', async () => {
    const withInvoice = submitted({ toInvoice: 2, invoices: [{ id: 'i1', number: 'SI-00001', status: 'Submitted', date: '2026-12-09', amount: 2360, detail: null }] });
    const { fetch } = at('/sales/delivery-challans/d1', [perm('delivery-challans', 'VRWUD'), perm('sales-invoices', 'VRW')], [
      ['GET', '/api/delivery-challans/d1', withInvoice],
      ['POST', '/api/delivery-challans/d1/cancel', jsonError()],
    ]);
    expect(await screen.findByRole('link', { name: 'Create invoice' })).toHaveAttribute('href', '/sales/invoices/new?dcId=d1');
    expect(screen.getByRole('table', { name: 'Goods' })).toHaveTextContent('₹720.00');
    expect(screen.getByRole('link', { name: 'SI-00001' })).toHaveAttribute('href', '/sales/invoices/i1');
    expect(screen.queryByRole('button', { name: 'Save draft' })).not.toBeInTheDocument();
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    await userEvent.click(screen.getByRole('button', { name: 'Cancel challan' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Cancel its invoices first');
    expect(calls(fetch)).toContain('POST /api/delivery-challans/d1/cancel');
  });

  it('without invoice rights there is no Create invoice, and a User cannot cancel', async () => {
    at('/sales/delivery-challans/d1', [perm('delivery-challans', 'VRWU')], [['GET', '/api/delivery-challans/d1', submitted()]]);
    expect(await screen.findByRole('heading', { name: /DC\/001\/2026-27/ })).toHaveTextContent('Submitted');
    expect(screen.queryByRole('link', { name: 'Create invoice' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Cancel challan' })).not.toBeInTheDocument();
  });
});

describe('Invoice from a delivery challan', () => {
  it('takes the challan’s P.O., store and lines; no store choice', async () => {
    const { fetch } = at('/sales/invoices/new?dcId=d1', [perm('sales-invoices', 'VRWUD')], [
      ['GET', '/api/delivery-challans?toInvoice=true*', paged([])],
      ['GET', '/api/delivery-challans/d1', submitted()], ['GET', '/api/customer-pos/po1', po()],
      ['POST', '/api/sales-invoices', invoice()], ['GET', '/api/sales-invoices/i1', invoice()],
    ]);
    await waitFor(() => expect(screen.getByRole('spinbutton', { name: 'Quantity 1' })).toHaveValue(6));
    expect(screen.getByText(/6 left to invoice on the challan/)).toBeInTheDocument();
    expect(screen.getByRole('combobox', { name: 'Issue from store' })).toBeDisabled();
    expect(screen.getByRole('combobox', { name: 'Against P.O.' })).toBeDisabled();
    expect(screen.getByText(/moves no stock/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByRole('button', { name: 'Issue invoice' })).toBeInTheDocument();
    expect(body(fetch, 'POST', '/api/sales-invoices')).toMatchObject({
      customerId: 'c1', customerPoId: 'po1', deliveryChallanId: 'd1', storeId: 's1',
      lines: [{ customerPoLineId: 'l1', deliveryChallanLineId: 'dl1', productId: 'fg', quantity: 6, rate: 500, taxRate: 18 }],
    });
    expect(screen.getByRole('link', { name: 'DC/001/2026-27' })).toHaveAttribute('href', '/sales/delivery-challans/d1');
  });
});

describe('Customer P.O. and dispatch', () => {
  it('a confirmed P.O. offers Dispatch and lists its challans with the dispatched quantity', async () => {
    at('/sales/customer-po/po1', [perm('customer-pos', 'VRWUD'), perm('delivery-challans', 'VRW')], [['GET', '/api/customer-pos/po1', po({
      deliveryChallans: [{ id: 'd1', number: 'DC/001/2026-27', status: 'Submitted', date: '2026-12-09', amount: 480, detail: '4 pcs' }],
    })]]);
    expect(await screen.findByRole('link', { name: 'Dispatch' })).toHaveAttribute('href', '/sales/delivery-challans/new?poId=po1');
    expect(screen.getByRole('link', { name: 'DC/001/2026-27' })).toHaveAttribute('href', '/sales/delivery-challans/d1');
    expect(screen.getByRole('columnheader', { name: 'Dispatched' })).toBeInTheDocument();
  });
});

function jsonError() {
  return new Response(JSON.stringify({ title: 'This challan has been invoiced. Cancel its invoices first.', status: 400 }),
    { status: 400, headers: { 'Content-Type': 'application/json' } });
}
