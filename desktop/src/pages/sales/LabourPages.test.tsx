import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Route as RouterRoute, Routes } from 'react-router-dom';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { LabourChallan, LabourInvoice, LabourWorkOrder } from '../../api/client';
import { calls, mockApi, perm, renderScreen, type Route } from '../../test/utils';
import {
  LabourChallanPage, LabourInvoicePage, LabourInvoicePrintPage, LabourWorkOrderPage, LabourWorkOrdersPage,
} from './LabourPages';

afterEach(() => vi.restoreAllMocks());

const body = (spy: ReturnType<typeof mockApi>, method: string, url: string) =>
  JSON.parse(String(spy.mock.calls.find(([u, i]) => String(u) === url && i?.method === method)![1]!.body));

const LOOKUPS: Route[] = [
  ['GET', '/api/sales/lookups/customers', [{ id: 'c1', name: 'Job Co', email: null, city: 'Pune', country: 'India' }]],
  ['GET', '/api/stock/items', [{ id: 'cast', sku: 'CUST-C', name: 'Customer casting', uom: 'NOS', stockQuantity: 0, unitPrice: 0 }]],
  ['GET', '/api/stock/stores', [{ id: 's1', code: 'MAIN', name: 'Main Store', location: null, isDefault: true, isActive: true }]],
];
const order = (over: Partial<LabourWorkOrder> = {}): LabourWorkOrder => ({
  id: 'lw1', number: 'LW/001/2026-27', status: 'Submitted', customerId: 'c1', customerName: 'Job Co', receivedDate: '2026-12-01',
  customerDcNo: 'JC/DC/77', customerDcDate: null, customerPoRef: null, storeId: 's1', store: 'Main Store', remarks: null, createdBy: null,
  createdAt: '', submittedAt: '', completedAt: null, cancelledAt: null,
  lines: [{ id: 'ol1', lineNo: 1, productId: 'cast', sku: 'CUST-C', productName: 'Customer casting', uom: 'NOS', process: 'Machining',
    quantity: 10, rate: 40, taxRate: 18, sacCode: '998898', returnedQty: 4, pending: 6 }],
  challans: [], invoices: [], ...over,
});
const challan = (over: Partial<LabourChallan> = {}): LabourChallan => ({
  id: 'lc1', number: 'LDC/001/2026-27', status: 'Submitted', labourWorkOrderId: 'lw1', labourWorkOrderNumber: 'LW/001/2026-27',
  customerDcNo: 'JC/DC/77', customerId: 'c1', customerName: 'Job Co', challanDate: '2026-12-02', vehicleNo: null, remarks: null, createdBy: null,
  createdAt: '', submittedAt: '', cancelledAt: null,
  lines: [{ id: 'cl1', lineNo: 1, labourWorkOrderLineId: 'ol1', productId: 'cast', sku: 'CUST-C', productName: 'Customer casting', uom: 'NOS',
    process: 'Machining', quantity: 6, invoicedQty: 0, pending: 0, rate: 40, taxRate: 18, sacCode: '998898' }],
  invoices: [], ...over,
});
const invoice = (over: Partial<LabourInvoice> = {}): LabourInvoice => ({
  id: 'li1', number: 'LI/001/2026-27', status: 'Draft', labourChallanId: 'lc1', labourChallanNumber: 'LDC/001/2026-27', labourWorkOrderId: 'lw1',
  labourWorkOrderNumber: 'LW/001/2026-27', customerDcNo: 'JC/DC/77', customerId: 'c1', customerName: 'Job Co', invoiceDate: '2026-12-03',
  dueDate: '2026-12-03', billingName: 'Job Co', billingAddress: 'Pune', billingTaxId: null, billingState: 'Maharashtra', remarks: null,
  subTotal: 240, taxTotal: 43.2, roundOff: -0.2, grandTotal: 283, interState: false, amountInWords: 'Rupees Two Hundred Eighty Three Only',
  taxSummary: [{ taxRate: 18, taxable: 240, tax: 43.2 }],
  company: { name: 'Maker Ltd', address: 'Chakan', state: 'Maharashtra', phone: null, email: null, taxId: '27AAACM0000A1Z1' },
  createdBy: null, createdAt: '', submittedAt: null, cancelledAt: null,
  lines: [{ lineNo: 1, labourChallanLineId: 'cl1', productId: 'cast', sku: 'CUST-C', productName: 'Customer casting', uom: 'NOS',
    process: 'Machining', sacCode: '998898', quantity: 6, rate: 40, taxRate: 18, amount: 240, taxAmount: 43.2, total: 283.2 }],
  ...over,
});

const all = (rights: string) => [perm('labour-work-orders', rights), perm('labour-challans', rights), perm('labour-work-invoices', rights)];
function at(path: string, element: JSX.Element, route: string, rights: string, routes: Route[]) {
  return renderScreen(<Routes><RouterRoute path={path} element={element} /></Routes>, all(rights), [...LOOKUPS, ...routes], route);
}

describe('Labour work screens', () => {
  it('lists labour work orders with received and returned quantities', async () => {
    at('/sales/labour-work-orders', <LabourWorkOrdersPage />, '/sales/labour-work-orders', 'VRWUD', [
      ['GET', '/api/labour-work-orders*', { items: [{ id: 'lw1', number: 'LW/001/2026-27', status: 'Submitted', receivedDate: '2026-12-01',
        customerName: 'Job Co', customerDcNo: 'JC/DC/77', received: 10, returned: 4, createdAt: '' }], page: 1, pageSize: 25, total: 1 }],
    ]);
    const table = await screen.findByRole('table', { name: 'Labour work orders' });
    expect(table).toHaveTextContent('JC/DC/77');
    expect(table).toHaveTextContent('Received');
    expect(screen.getByRole('link', { name: 'Receive material' })).toHaveAttribute('href', '/sales/labour-work-orders/new');
  });

  it('receives customer material: item, work, labour rate and GST, kept in the default store', async () => {
    const { fetch } = at('/sales/labour-work-orders/:id', <LabourWorkOrderPage />, '/sales/labour-work-orders/new', 'VRWUD', [
      ['POST', '/api/labour-work-orders', order({ status: 'Draft' })], ['GET', '/api/labour-work-orders/lw1', order({ status: 'Draft' })],
    ]);
    await screen.findByRole('option', { name: 'Job Co' });
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Customer' }), 'c1');
    await waitFor(() => expect(screen.getByRole('combobox', { name: 'Kept in store' })).toHaveValue('s1'));
    await userEvent.type(screen.getByRole('textbox', { name: 'Their challan no.' }), 'JC/DC/77');
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Item 1' }), 'cast');
    await userEvent.type(screen.getByRole('textbox', { name: 'Process 1' }), 'Machining');
    await userEvent.clear(screen.getByRole('spinbutton', { name: 'Quantity 1' }));
    await userEvent.type(screen.getByRole('spinbutton', { name: 'Quantity 1' }), '10');
    await userEvent.type(screen.getByRole('spinbutton', { name: 'Labour rate 1' }), '40');
    await userEvent.type(screen.getByRole('textbox', { name: 'SAC 1' }), '998898');
    await userEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByRole('status')).toHaveTextContent('Draft saved');
    expect(body(fetch, 'POST', '/api/labour-work-orders')).toMatchObject({
      customerId: 'c1', customerDcNo: 'JC/DC/77', storeId: 's1',
      lines: [{ productId: 'cast', process: 'Machining', quantity: 10, rate: 40, taxRate: 18, sacCode: '998898' }],
    });
    expect(screen.getByRole('button', { name: 'Receive' })).toBeInTheDocument();
  });

  it('a received order shows what is still with us and offers to return it', async () => {
    at('/sales/labour-work-orders/:id', <LabourWorkOrderPage />, '/sales/labour-work-orders/lw1', 'VRWUD', [
      ['GET', '/api/labour-work-orders/lw1', order({ challans: [{ id: 'lc1', number: 'LDC/001/2026-27', status: 'Submitted', date: '2026-12-02',
        amount: 0, detail: '4 returned' }] })],
    ]);
    expect(await screen.findByRole('heading', { name: /LW\/001\/2026-27/ })).toHaveTextContent('Received');
    expect(screen.getByRole('table', { name: 'Material' })).toHaveTextContent('6');
    expect(screen.getByRole('link', { name: 'Return material' })).toHaveAttribute('href', '/sales/labour-challans/new?orderId=lw1');
    expect(screen.getByRole('link', { name: 'LDC/001/2026-27' })).toHaveAttribute('href', '/sales/labour-challans/lc1');
    expect(screen.getByRole('button', { name: 'Cancel order' })).toBeInTheDocument();
  });

  it('a challan from an order returns everything still with us', async () => {
    const { fetch } = at('/sales/labour-challans/:id', <LabourChallanPage />, '/sales/labour-challans/new?orderId=lw1', 'VRWUD', [
      ['GET', '/api/labour-work-orders/lw1', order()], ['GET', '/api/labour-work-orders*', { items: [], page: 1, pageSize: 25, total: 0 }],
      ['POST', '/api/labour-challans', challan({ status: 'Draft' })], ['GET', '/api/labour-challans/lc1', challan({ status: 'Draft' })],
    ]);
    await waitFor(() => expect(screen.getByRole('spinbutton', { name: 'Quantity CUST-C' })).toHaveValue(6));
    expect(screen.getByText(/their challan JC\/DC\/77/)).toBeInTheDocument();
    await userEvent.type(screen.getByRole('textbox', { name: 'Vehicle no.' }), 'MH12AB1234');
    await userEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByRole('status')).toHaveTextContent('Draft saved');
    expect(body(fetch, 'POST', '/api/labour-challans')).toMatchObject({
      labourWorkOrderId: 'lw1', vehicleNo: 'MH12AB1234', lines: [{ labourWorkOrderLineId: 'ol1', quantity: 6 }],
    });
  });

  it('a labour invoice from a challan starts at the order rate and GST and totals to the rupee', async () => {
    const { fetch } = at('/sales/labour-work-invoices/:id', <LabourInvoicePage />, '/sales/labour-work-invoices/new?challanId=lc1', 'VRWUD', [
      ['GET', '/api/labour-challans/lc1', challan()], ['GET', '/api/labour-challans*', { items: [], page: 1, pageSize: 25, total: 0 }],
      ['POST', '/api/labour-invoices', invoice()], ['GET', '/api/labour-invoices/li1', invoice()],
    ]);
    await waitFor(() => expect(screen.getByRole('spinbutton', { name: 'Quantity CUST-C' })).toHaveValue(6));
    expect(screen.getByRole('spinbutton', { name: 'Labour rate CUST-C' })).toHaveValue(40);
    expect(screen.getByRole('table', { name: 'Totals' })).toHaveTextContent('₹283.00');        // 240 + 43.20, rounded
    await userEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByRole('status')).toHaveTextContent('Draft saved');
    expect(body(fetch, 'POST', '/api/labour-invoices')).toMatchObject({
      labourChallanId: 'lc1', lines: [{ labourChallanLineId: 'cl1', quantity: 6, rate: 40, taxRate: 18 }],
    });
    expect(screen.getByRole('button', { name: 'Issue invoice' })).toBeInTheDocument();
  });

  it('issuing and read-only rights', async () => {
    const { fetch } = at('/sales/labour-work-invoices/:id', <LabourInvoicePage />, '/sales/labour-work-invoices/li1', 'VRWU', [
      ['GET', '/api/labour-invoices/li1', invoice()], ['GET', '/api/labour-challans/lc1', challan()],
      ['POST', '/api/labour-invoices/li1/submit', invoice({ status: 'Submitted' })],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Issue invoice' }));
    expect(await screen.findByRole('status')).toHaveTextContent('Invoice issued');
    expect(calls(fetch)).toContain('POST /api/labour-invoices/li1/submit');
    expect(screen.queryByRole('button', { name: 'Cancel invoice' })).not.toBeInTheDocument();   // no Delete right
    expect(screen.getByRole('table', { name: 'Totals' })).toHaveTextContent('CGST');
  });

  it('prints a job-work tax invoice with SAC, both challans and the GST split', async () => {
    at('/sales/labour-work-invoices/:id/print', <LabourInvoicePrintPage />, '/sales/labour-work-invoices/li1/print', 'VR', [
      ['GET', '/api/labour-invoices/li1', invoice({ status: 'Submitted' })],
    ]);
    const doc = await screen.findByRole('article', { name: 'Labour invoice' });
    expect(doc).toHaveTextContent('Tax Invoice (Job Work)');
    expect(doc).toHaveTextContent('Our challanLDC/001/2026-27');
    expect(doc).toHaveTextContent('Your challanJC/DC/77');
    expect(doc).toHaveTextContent('998898');
    expect(doc).not.toHaveTextContent('DRAFT');
    expect(screen.getByRole('table', { name: 'Tax summary' })).toHaveTextContent('CGST');
  });
});
