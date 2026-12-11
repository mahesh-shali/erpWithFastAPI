import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Route as RouterRoute, Routes } from 'react-router-dom';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { GoodsReceipt, PendingApproval, PurchaseOrder, Vendor } from '../../api/client';
import { calls, jsonResponse, mockApi, perm, renderScreen, type Route } from '../../test/utils';
import { AuthorisationPage } from '../planning/AuthorisationPage';
import { PurchaseOrderPage, PurchaseOrdersPage, poTotals } from './PurchaseOrderPages';
import { GoodsReceiptPage, GoodsReceiptsPage } from './GoodsReceiptPages';

afterEach(() => vi.restoreAllMocks());

const body = (spy: ReturnType<typeof mockApi>, method: string, url: string) =>
  JSON.parse(String(spy.mock.calls.find(([u, i]) => String(u) === url && i?.method === method)![1]!.body));
const paged = <T,>(items: T[]) => ({ items, page: 1, pageSize: 25, total: items.length });

const vendor = (over: Partial<Vendor> = {}): Vendor => ({
  id: 'v1', name: 'Steel Mart', contactPerson: null, email: null, phone: null, taxId: '29AAAAA0000A1Z5', pan: null, address: null,
  city: 'Bengaluru', state: 'Karnataka', postalCode: null, country: 'India', paymentTermsDays: 45, bankName: null, bankAccountNo: null,
  bankIfsc: null, notes: null, ...over,
});
const items = [
  { id: 'rm', sku: 'RM-1', name: 'Brass rod', uom: 'KG', stockQuantity: 90, unitPrice: 60, standardCost: 50, taxRate: 18, hsnCode: null },
  { id: 'cn', sku: 'CN-1', name: 'Oil', uom: 'L', stockQuantity: 5, unitPrice: 0, standardCost: 0, taxRate: 5, hsnCode: null },
];
const LOOKUPS: Route[] = [['GET', '/api/purchase/lookups/vendors', [vendor()]], ['GET', '/api/stock/items', items]];

const po = (over: Partial<PurchaseOrder> = {}): PurchaseOrder => ({
  id: 'po1', number: 'PO/001/2026-27', poType: 'Purchase', vendorId: 'v1', vendorName: 'Steel Mart', vendorState: 'Karnataka',
  vendorTaxId: '29AAAAA0000A1Z5', poDate: '2026-12-01', deliveryDate: '2026-12-20', vendorQuoteRef: 'VQ-17', paymentTerms: '45 days',
  deliveryTerms: null, remarks: null, status: 'Pending', approvalStatus: 'Pending', approvedBy: null, approvedAt: null, approvalRemarks: null,
  grossTotal: 1000, discountTotal: 100, subTotal: 900, freight: 100, packingForwarding: 0, insurance: 0, taxableTotal: 1000,
  chargesTax: 18, taxTotal: 180, otherCharges: 0, roundOff: 0, grandTotal: 1180, isInterState: false,
  amountInWords: 'Rupees One Thousand One Hundred Eighty Only', createdBy: 'Demo Manager', createdAt: '2026-12-01T10:00:00Z', closedAt: null,
  lines: [{ id: 'l1', lineNo: 1, productId: 'rm', sku: 'RM-1', productName: 'Brass rod', uom: 'KG', hsnCode: null, quantity: 20, rate: 50,
    discountPercent: 10, taxRate: 18, amount: 900, taxAmount: 162, dueDate: '2026-12-20', receivedQty: 0, pending: 20 }],
  receipts: [], ...over,
});

function at(route: string, pages: ReturnType<typeof perm>[], routes: Route[]) {
  return renderScreen(<Routes><RouterRoute path="/purchase/orders/:id" element={<PurchaseOrderPage />} /></Routes>, pages,
    [...LOOKUPS, ...routes], route);
}

describe('poTotals (same maths as the server)', () => {
  it('discounts lines, taxes the charges at the highest line rate and rounds to the rupee', () => {
    const line = (q: string, r: string, d: string, g: string) => ({ productId: 'x', quantity: q, rate: r, discountPercent: d, taxRate: g, dueDate: '' });
    const t = poTotals([line('10', '100', '10', '18'), line('5', '200', '0', '5')], { freight: 100, pf: 50, insurance: 0, other: 10.3 });
    expect(t).toMatchObject({ gross: 2000, discount: 100, sub: 1900, taxable: 2050, chargesTax: 27, tax: 239, grand: 2299, roundOff: -0.3 });
  });
});

describe('Purchase orders list', () => {
  it('shows approval and document status and filters on the server', async () => {
    const { fetch } = renderScreen(<PurchaseOrdersPage />, [perm('purchase-orders', 'VRW')], [
      ['GET', '/api/purchase-orders*', paged([{ id: 'po1', number: 'PO/001/2026-27', poType: 'Subcontract', vendorName: 'Steel Mart',
        poDate: '2026-12-01', deliveryDate: null, status: 'Short Closed', approvalStatus: 'Authorized', lineCount: 1, grandTotal: 1180,
        orderedQty: 20, receivedQty: 12, createdAt: '' }])],
    ]);
    const row = (await screen.findByRole('link', { name: 'PO/001/2026-27' })).closest('tr')!;
    expect(within(row).getByText('Authorized')).toHaveClass('status-authorized');
    expect(within(row).getByText('Short Closed')).toHaveClass('status-short-closed');
    expect(within(row).getByText('Subcontract')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'New purchase order' })).toHaveAttribute('href', '/purchase/orders/new');

    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Approval' }), 'Pending');
    await waitFor(() => expect(calls(fetch)).toContain('GET /api/purchase-orders?approval=Pending&page=1&pageSize=25'));
  });
});

describe('Purchase order form', () => {
  it('creates an order with vendor terms, item cost, GST and charges', async () => {
    const { fetch } = at('/purchase/orders/new', [perm('purchase-orders', 'VRWUD')], [
      ['POST', '/api/purchase-orders', po()], ['GET', '/api/purchase-orders/po1', po()],
    ]);
    await screen.findByRole('option', { name: 'RM-1 · Brass rod' });
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Vendor' }), 'v1');
    expect(screen.getByLabelText('Payment terms')).toHaveValue('45 days');
    expect(screen.getByText(/GSTIN 29AAAAA0000A1Z5 · Karnataka/)).toBeInTheDocument();
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Order type' }), 'Subcontract');
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Item 1' }), 'rm');
    expect(screen.getByRole('spinbutton', { name: 'Rate 1' })).toHaveValue(50); // standard cost, not the sales price
    expect(screen.getByRole('spinbutton', { name: 'GST 1' })).toHaveValue(18);
    await userEvent.clear(screen.getByRole('spinbutton', { name: 'Quantity 1' }));
    await userEvent.type(screen.getByRole('spinbutton', { name: 'Quantity 1' }), '20');
    await userEvent.clear(screen.getByRole('spinbutton', { name: 'Discount 1' }));
    await userEvent.type(screen.getByRole('spinbutton', { name: 'Discount 1' }), '10');
    await userEvent.clear(screen.getByLabelText('Freight'));
    await userEvent.type(screen.getByLabelText('Freight'), '100');

    const totals = screen.getByRole('table', { name: 'Totals' });
    expect(within(totals).getByRole('row', { name: /Taxable total/ })).toHaveTextContent('₹1,000.00');
    expect(within(totals).getByRole('row', { name: /^GST/ })).toHaveTextContent('₹180.00'); // 162 + 18 on freight
    expect(within(totals).getByRole('row', { name: /Grand total/ })).toHaveTextContent('₹1,180.00');

    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByRole('status')).toHaveTextContent('waits for authorisation');
    expect(body(fetch, 'POST', '/api/purchase-orders')).toMatchObject({
      vendorId: 'v1', poType: 'Subcontract', paymentTerms: '45 days', freight: 100, otherCharges: 0,
      lines: [{ productId: 'rm', quantity: 20, rate: 50, discountPercent: 10, taxRate: 18, dueDate: null }],
    });
  });

  it('an approver authorizes a pending order, which then becomes read-only', async () => {
    let current = po();
    const { fetch } = at('/purchase/orders/po1', [perm('purchase-orders', 'VRWUD'), perm('authorisation', 'VRU')], [
      ['GET', '/api/purchase-orders/po1', () => current],
      ['POST', '/api/approvals/purchase-order/po1/approve', () => {
        current = po({ approvalStatus: 'Authorized', approvedBy: 'Demo Admin', approvedAt: '2026-12-02T09:00:00Z' });
        return { type: 'purchase-order', id: 'po1', number: current.number, approvalStatus: 'Authorized' };
      }],
    ]);
    expect(await screen.findByRole('button', { name: 'Save' })).toBeInTheDocument(); // pending: still editable
    await userEvent.click(screen.getByRole('button', { name: 'Authorize' }));

    expect(await screen.findByText(/Authorized by Demo Admin/)).toBeInTheDocument();
    expect(calls(fetch)).toContain('POST /api/approvals/purchase-order/po1/approve');
    expect(screen.queryByRole('button', { name: 'Save' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Delete' })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Cancel order' })).toBeInTheDocument();
    expect(screen.getByRole('columnheader', { name: 'Pending' })).toBeInTheDocument();
  });

  it('rejecting asks for a reason', async () => {
    let current = po();
    const { fetch } = at('/purchase/orders/po1', [perm('purchase-orders', 'VR'), perm('authorisation', 'VRU')], [
      ['GET', '/api/purchase-orders/po1', () => current],
      ['POST', '/api/approvals/purchase-order/po1/reject', () => {
        current = po({ approvalStatus: 'Rejected', approvedBy: 'Demo Admin', approvalRemarks: 'Rate too high' });
        return { type: 'purchase-order', id: 'po1', number: current.number, approvalStatus: 'Rejected' };
      }],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Reject' }));
    const form = screen.getByRole('form', { name: 'Reject order' });
    await userEvent.type(within(form).getByLabelText('Reason for rejecting'), 'Rate too high');
    await userEvent.click(within(form).getByRole('button', { name: 'Reject order' }));

    expect(await screen.findByRole('note')).toHaveTextContent('Rejected by Demo Admin: Rate too high');
    expect(body(fetch, 'POST', '/api/approvals/purchase-order/po1/reject')).toEqual({ reason: 'Rate too high' });
  });

  it('a rejected order is edited and sent again', async () => {
    const rejected = po({ approvalStatus: 'Rejected', approvalRemarks: 'Rate too high', approvedBy: 'Demo Admin' });
    const { fetch } = at('/purchase/orders/po1', [perm('purchase-orders', 'VRWU')], [
      ['GET', '/api/purchase-orders/po1', rejected], ['PUT', '/api/purchase-orders/po1', po()],
    ]);
    expect(await screen.findByRole('note')).toHaveTextContent('save it to send it again');
    await screen.findByRole('option', { name: 'RM-1 · Brass rod' });
    await userEvent.clear(screen.getByRole('spinbutton', { name: 'Rate 1' }));
    await userEvent.type(screen.getByRole('spinbutton', { name: 'Rate 1' }), '45');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByRole('status')).toHaveTextContent('sent for approval again');
    expect(body(fetch, 'PUT', '/api/purchase-orders/po1').lines[0].rate).toBe(45);
  });

  it('without the Update right on Authorisation there is no Authorize button', async () => {
    at('/purchase/orders/po1', [perm('purchase-orders', 'VRWU'), perm('authorisation', 'VR')], [['GET', '/api/purchase-orders/po1', po()]]);
    await screen.findByRole('button', { name: 'Save' });
    expect(screen.queryByRole('button', { name: 'Authorize' })).not.toBeInTheDocument();
  });

  it('an authorized order shows the CGST / SGST split, or IGST between states', async () => {
    at('/purchase/orders/po1', [perm('purchase-orders', 'VR')], [['GET', '/api/purchase-orders/po1', po({ approvalStatus: 'Authorized' })]]);
    const totals = await screen.findByRole('table', { name: 'Totals' });
    expect(within(totals).getByRole('row', { name: /CGST/ })).toHaveTextContent('₹90.00');
    expect(within(totals).getByRole('row', { name: /SGST/ })).toHaveTextContent('₹90.00');
    expect(screen.getByText('Rupees One Thousand One Hundred Eighty Only')).toBeInTheDocument();
  });

  it('shows IGST for an inter-state vendor', async () => {
    at('/purchase/orders/po1', [perm('purchase-orders', 'VR')],
      [['GET', '/api/purchase-orders/po1', po({ approvalStatus: 'Authorized', isInterState: true })]]);
    const totals = await screen.findByRole('table', { name: 'Totals' });
    expect(within(totals).getByRole('row', { name: /IGST/ })).toHaveTextContent('₹180.00');
    expect(within(totals).queryByRole('row', { name: /CGST/ })).not.toBeInTheDocument();
  });

  it('shows the server error', async () => {
    at('/purchase/orders/po1', [perm('purchase-orders', 'VR')], [['GET', '/api/purchase-orders/po1', jsonResponse({ title: 'Purchase order not found.' }, 404)]]);
    expect(await screen.findByRole('alert')).toHaveTextContent('Purchase order not found.');
  });
});

const pending = (over: Partial<PendingApproval> = {}): PendingApproval => ({
  type: 'purchase-order', typeName: 'Purchase Order', id: 'po1', number: 'PO/001/2026-27', date: '2026-12-01', party: 'Steel Mart',
  amount: 1180, createdBy: 'Demo Manager', createdAt: '2026-12-01T10:00:00Z', route: '/purchase/orders/po1', ...over,
});

describe('Authorisation screen', () => {
  it('lists pending documents with links and counts per type', async () => {
    renderScreen(<AuthorisationPage />, [perm('authorisation', 'VRU')], [
      ['GET', '/api/approvals/types', [{ type: 'purchase-order', name: 'Purchase Order', pending: 1 }]],
      ['GET', '/api/approvals/pending*', [pending()]],
    ]);
    const table = await screen.findByRole('table', { name: 'Pending approvals' });
    expect(within(table).getByRole('link', { name: 'PO/001/2026-27' })).toHaveAttribute('href', '/purchase/orders/po1');
    expect(within(table).getByText('Demo Manager')).toBeInTheDocument();
    expect(screen.getByRole('option', { name: 'Purchase Order (1)' })).toBeInTheDocument();
  });

  it('authorizes and reloads the list', async () => {
    let list = [pending(), pending({ id: 'po2', number: 'PO/002/2026-27' })];
    const { fetch } = renderScreen(<AuthorisationPage />, [perm('authorisation', 'VRU')], [
      ['GET', '/api/approvals/types', []],
      ['GET', '/api/approvals/pending*', () => list],
      ['POST', '/api/approvals/purchase-order/po1/approve', () => {
        list = list.slice(1);
        return { type: 'purchase-order', id: 'po1', number: 'PO/001/2026-27', approvalStatus: 'Authorized' };
      }],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Authorize PO/001/2026-27' }));
    expect(await screen.findByRole('status')).toHaveTextContent('PO/001/2026-27 authorized.');
    await waitFor(() => expect(screen.queryByRole('link', { name: 'PO/001/2026-27' })).not.toBeInTheDocument());
    expect(calls(fetch)).toContain('POST /api/approvals/purchase-order/po1/approve');
  });

  it('rejects with a reason typed in the row', async () => {
    const { fetch } = renderScreen(<AuthorisationPage />, [perm('authorisation', 'VRU')], [
      ['GET', '/api/approvals/types', []],
      ['GET', '/api/approvals/pending*', [pending()]],
      ['POST', '/api/approvals/purchase-order/po1/reject', { type: 'purchase-order', id: 'po1', number: 'PO/001/2026-27', approvalStatus: 'Rejected' }],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Reject PO/001/2026-27' }));
    const form = screen.getByRole('form', { name: 'Reject PO/001/2026-27' });
    await userEvent.type(within(form).getByLabelText('Reason'), 'Wrong vendor');
    await userEvent.click(within(form).getByRole('button', { name: 'Reject' }));
    expect(await screen.findByRole('status')).toHaveTextContent('PO/001/2026-27 rejected.');
    expect(body(fetch, 'POST', '/api/approvals/purchase-order/po1/reject')).toEqual({ reason: 'Wrong vendor' });
  });

  it('view-only users see the list without buttons', async () => {
    renderScreen(<AuthorisationPage />, [perm('authorisation', 'VR')], [
      ['GET', '/api/approvals/types', []], ['GET', '/api/approvals/pending*', [pending()]],
    ]);
    await screen.findByRole('link', { name: 'PO/001/2026-27' });
    expect(screen.queryByRole('button', { name: /Authorize/ })).not.toBeInTheDocument();
    expect(screen.getByText(/authorizing needs the Update right/)).toBeInTheDocument();
  });

  it('shows the conflict when someone else decided first', async () => {
    renderScreen(<AuthorisationPage />, [perm('authorisation', 'VRU')], [
      ['GET', '/api/approvals/types', []], ['GET', '/api/approvals/pending*', [pending()]],
      ['POST', '/api/approvals/purchase-order/po1/approve', jsonResponse({ title: 'PO/001/2026-27 is already authorized.' }, 409)],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Authorize PO/001/2026-27' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('already authorized');
  });

  it('says so when nothing waits', async () => {
    renderScreen(<AuthorisationPage />, [perm('authorisation', 'VR')], [
      ['GET', '/api/approvals/types', []], ['GET', '/api/approvals/pending*', []],
    ]);
    expect(await screen.findByText('Nothing waits for approval.')).toBeInTheDocument();
  });
});

// ---------------------------------------------------------------- Receiving against an authorized order
const authorized = (over: Partial<PurchaseOrder> = {}) => po({
  approvalStatus: 'Authorized',
  lines: [
    { ...po().lines[0], receivedQty: 5, pending: 15 },
    { id: 'l2', lineNo: 2, productId: 'cn', sku: 'CN-1', productName: 'Oil', uom: 'L', hsnCode: null, quantity: 4, rate: 10,
      discountPercent: 0, taxRate: 5, amount: 40, taxAmount: 2, dueDate: null, receivedQty: 4, pending: 0 },
  ],
  receipts: [{ id: 'g0', number: 'GRN/001/2026-27', status: 'Submitted', date: '2026-12-03', amount: 9, detail: 'DC-77' }],
  ...over,
});

describe('Purchase order: receiving', () => {
  it('offers Receive goods and Short close, and lists the GRNs', async () => {
    at('/purchase/orders/po1', [perm('purchase-orders', 'VRWUD'), perm('goods-receipts', 'VRW')], [['GET', '/api/purchase-orders/po1', authorized()]]);
    expect(await screen.findByRole('link', { name: 'Receive goods' })).toHaveAttribute('href', '/purchase/grn/new?poId=po1');
    expect(screen.getByRole('button', { name: 'Short close' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Cancel order' })).not.toBeInTheDocument(); // something was received
    const received = screen.getByRole('region', { name: 'Goods received' });
    expect(within(received).getByRole('link', { name: 'GRN/001/2026-27' })).toHaveAttribute('href', '/purchase/grn/g0');
    expect(received).toHaveTextContent('9 units · vendor DC DC-77');
  });

  it('short-closes after confirmation', async () => {
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    const { fetch } = at('/purchase/orders/po1', [perm('purchase-orders', 'VRWU')], [
      ['GET', '/api/purchase-orders/po1', authorized()],
      ['POST', '/api/purchase-orders/po1/short-close', authorized({ status: 'Short Closed' })],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Short close' }));
    expect(await screen.findByRole('status')).toHaveTextContent('Short-closed');
    expect(calls(fetch)).toContain('POST /api/purchase-orders/po1/short-close');
    expect(screen.getByText('Short Closed')).toHaveClass('status-short-closed');
    expect(screen.queryByRole('link', { name: 'Receive goods' })).not.toBeInTheDocument();
  });

  it('no Receive goods without the GRN right', async () => {
    at('/purchase/orders/po1', [perm('purchase-orders', 'VRWUD')], [['GET', '/api/purchase-orders/po1', authorized()]]);
    await screen.findByRole('button', { name: 'Short close' });
    expect(screen.queryByRole('link', { name: 'Receive goods' })).not.toBeInTheDocument();
  });
});

const grn = (over: Partial<GoodsReceipt> = {}): GoodsReceipt => ({
  id: 'g1', number: 'GRN/002/2026-27', status: 'Draft', purchaseOrderId: 'po1', poNumber: 'PO/001/2026-27', poType: 'Purchase',
  vendorId: 'v1', vendorName: 'Steel Mart', grnDate: '2026-12-05', vendorDocNo: 'DC-88', vendorDocDate: '2026-12-04', vehicleNo: 'MH12AB1234',
  remarks: null, totalQty: 10, createdBy: 'Demo Manager', createdAt: '2026-12-05T10:00:00Z', submittedAt: null, cancelledAt: null,
  inspectionStatus: 'Pending', inspectedBy: null, inspectedAt: null, inspectionRemarks: null, creditNotes: [], bills: [], debitNotes: [],
  lines: [{ id: 'gl1', lineNo: 1, purchaseOrderLineId: 'l1', productId: 'rm', sku: 'RM-1', productName: 'Brass rod', uom: 'KG',
    orderedQty: 20, receivedOnPo: 5, pendingOnPo: 15, quantity: 10, remarks: null, acceptedQty: 0, rejectedQty: 0, rejectionReason: null, creditedQty: 0, billedQty: 0, returnedQty: 0 }],
  ...over,
});

function atGrn(route: string, pages: ReturnType<typeof perm>[], routes: Route[]) {
  return renderScreen(<Routes><RouterRoute path="/purchase/grn/:id" element={<GoodsReceiptPage />} /></Routes>, pages, [
    ['GET', '/api/goods-receipts/open-orders', [{ id: 'po1', number: 'PO/001/2026-27', status: 'Pending', date: '2026-12-01', amount: 1180, detail: 'Steel Mart' }]],
    ['GET', '/api/purchase-orders/po1', authorized()],
    ...routes,
  ], route);
}

describe('Goods received notes list', () => {
  it('lists GRNs with their order and vendor document', async () => {
    renderScreen(<GoodsReceiptsPage />, [perm('goods-receipts', 'VRW')], [
      ['GET', '/api/goods-receipts*', paged([{ id: 'g1', number: 'GRN/002/2026-27', status: 'Submitted', grnDate: '2026-12-05',
        poNumber: 'PO/001/2026-27', vendorName: 'Steel Mart', vendorDocNo: null, lineCount: 1, totalQty: 10, createdAt: '',
        inspectionStatus: 'Pending', acceptedQty: 0, rejectedQty: 0 }])],
    ]);
    const row = (await screen.findByRole('link', { name: 'GRN/002/2026-27' })).closest('tr')!;
    expect(row).toHaveTextContent('PO/001/2026-27');
    expect(row).toHaveTextContent('—');
    expect(within(row).getByText('Submitted')).toHaveClass('status-submitted');
    expect(screen.getByRole('link', { name: 'New GRN' })).toHaveAttribute('href', '/purchase/grn/new');
  });
});

describe('Goods received note form', () => {
  it('opened from an order, it lists the pending lines with the pending quantity filled in', async () => {
    const { fetch } = atGrn('/purchase/grn/new?poId=po1', [perm('goods-receipts', 'VRWUD')], [
      ['POST', '/api/goods-receipts', grn()], ['GET', '/api/goods-receipts/g1', grn()],
    ]);
    const receive = await screen.findByRole('spinbutton', { name: 'Receive RM-1' });
    expect(receive).toHaveValue(15);
    expect(screen.queryByRole('spinbutton', { name: 'Receive CN-1' })).not.toBeInTheDocument(); // fully received
    expect(screen.getByRole('combobox', { name: 'Purchase order' })).toHaveValue('po1');
    expect(screen.getByText('Steel Mart · Purchase')).toBeInTheDocument();

    await userEvent.clear(receive);
    await userEvent.type(receive, '10');
    await userEvent.type(screen.getByLabelText('Vendor DC / invoice no.'), 'DC-88');
    await userEvent.type(screen.getByLabelText('Vehicle no.'), 'MH12AB1234');
    expect(screen.getByRole('row', { name: /Total receiving/ })).toHaveTextContent('10');
    await userEvent.click(screen.getByRole('button', { name: 'Save draft' }));

    expect(await screen.findByRole('status')).toHaveTextContent('Draft saved');
    expect(body(fetch, 'POST', '/api/goods-receipts')).toMatchObject({
      purchaseOrderId: 'po1', vendorDocNo: 'DC-88', vehicleNo: 'MH12AB1234',
      lines: [{ purchaseOrderLineId: 'l1', quantity: 10, remarks: null }],
    });
  });

  it('refuses to save with every quantity at zero', async () => {
    const { fetch } = atGrn('/purchase/grn/new?poId=po1', [perm('goods-receipts', 'VRW')], []);
    const receive = await screen.findByRole('spinbutton', { name: 'Receive RM-1' });
    await userEvent.clear(receive);
    await userEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('at least one item');
    expect(calls(fetch).some((c) => c.startsWith('POST'))).toBe(false);
  });

  it('submits a draft, which then becomes read-only', async () => {
    const { fetch } = atGrn('/purchase/grn/g1', [perm('goods-receipts', 'VRWUD')], [
      ['GET', '/api/goods-receipts/g1', grn()],
      ['POST', '/api/goods-receipts/g1/submit', grn({ status: 'Submitted', submittedAt: '2026-12-05T11:00:00Z' })],
    ]);
    expect(await screen.findByRole('spinbutton', { name: 'Receive RM-1' })).toHaveValue(10); // the draft's own quantity
    await userEvent.click(screen.getByRole('button', { name: 'Submit' }));
    expect(await screen.findByRole('status')).toHaveTextContent('recorded as received');
    expect(calls(fetch)).toContain('POST /api/goods-receipts/g1/submit');
    expect(screen.queryByRole('button', { name: 'Save draft' })).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'PO/001/2026-27' })).toHaveAttribute('href', '/purchase/orders/po1');
    expect(screen.getByRole('button', { name: 'Cancel GRN' })).toBeInTheDocument();
  });

  it('cancels a submitted GRN after confirmation', async () => {
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    atGrn('/purchase/grn/g1', [perm('goods-receipts', 'VRWUD')], [
      ['GET', '/api/goods-receipts/g1', grn({ status: 'Submitted' })],
      ['POST', '/api/goods-receipts/g1/cancel', grn({ status: 'Cancelled' })],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Cancel GRN' }));
    expect(await screen.findByRole('status')).toHaveTextContent('pending again');
    expect(screen.getByText('Cancelled')).toHaveClass('status-cancelled');
  });

  it('shows the server refusal on submit', async () => {
    atGrn('/purchase/grn/g1', [perm('goods-receipts', 'VRWU')], [
      ['GET', '/api/goods-receipts/g1', grn()],
      ['POST', '/api/goods-receipts/g1/submit', jsonResponse({ title: 'Only 2 more of RM-1 can be received (18 of 20 already in).' }, 400)],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Submit' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Only 2 more of RM-1');
  });

  it('read-only users see the lines without inputs or actions', async () => {
    atGrn('/purchase/grn/g1', [perm('goods-receipts', 'VR')], [['GET', '/api/goods-receipts/g1', grn()]]);
    const row = (await screen.findByText('RM-1 · Brass rod')).closest('tr')!;
    expect(row).toHaveTextContent('10');
    expect(screen.queryByRole('spinbutton')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Submit' })).not.toBeInTheDocument();
  });
});
