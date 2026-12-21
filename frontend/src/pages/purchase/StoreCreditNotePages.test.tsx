import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Route as RouterRoute, Routes } from 'react-router-dom';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { GoodsReceipt, StoreCreditNote } from '../../api/client';
import { calls, jsonResponse, mockApi, perm, renderScreen, type Route } from '../../test/utils';
import { IncomingInspectionPage, IncomingInspectionsPage } from '../inspection/IncomingInspectionPages';
import { GoodsReceiptPage } from './GoodsReceiptPages';
import { StoreCreditNotePage, StoreCreditNotesPage } from './StoreCreditNotePages';

afterEach(() => vi.restoreAllMocks());

const body = (spy: ReturnType<typeof mockApi>, method: string, url: string) =>
  JSON.parse(String(spy.mock.calls.find(([u, i]) => String(u) === url && i?.method === method)![1]!.body));
const paged = <T,>(items: T[]) => ({ items, page: 1, pageSize: 25, total: items.length });

/** A submitted GRN of 10 × RM-1 and 4 × CN-1, not inspected yet. */
const grn = (over: Partial<GoodsReceipt> = {}): GoodsReceipt => ({
  id: 'g1', number: 'GRN/002/2026-27', status: 'Submitted', purchaseOrderId: 'po1', poNumber: 'PO/001/2026-27', poType: 'Purchase',
  vendorId: 'v1', vendorName: 'Steel Mart', grnDate: '2026-12-05', vendorDocNo: 'DC-88', vendorDocDate: null, vehicleNo: null,
  remarks: null, totalQty: 14, createdBy: 'Demo Manager', createdAt: '2026-12-05T10:00:00Z', submittedAt: '2026-12-05T11:00:00Z',
  cancelledAt: null, inspectionStatus: 'Pending', inspectedBy: null, inspectedAt: null, inspectionRemarks: null, creditNotes: [], bills: [], debitNotes: [],
  lines: [
    { id: 'gl1', lineNo: 1, purchaseOrderLineId: 'l1', productId: 'rm', sku: 'RM-1', productName: 'Brass rod', uom: 'KG', orderedQty: 10,
      receivedOnPo: 10, pendingOnPo: 0, quantity: 10, remarks: null, acceptedQty: 0, rejectedQty: 0, rejectionReason: null, creditedQty: 0, billedQty: 0, returnedQty: 0 },
    { id: 'gl2', lineNo: 2, purchaseOrderLineId: 'l2', productId: 'cn', sku: 'CN-1', productName: 'Connector', uom: 'NOS', orderedQty: 4,
      receivedOnPo: 4, pendingOnPo: 0, quantity: 4, remarks: null, acceptedQty: 0, rejectedQty: 0, rejectionReason: null, creditedQty: 0, billedQty: 0, returnedQty: 0 },
  ],
  ...over,
});
const inspected = (over: Partial<GoodsReceipt> = {}) => grn({
  inspectionStatus: 'Inspected', inspectedBy: 'QC Lead', inspectedAt: '2026-12-06T09:00:00Z',
  lines: grn().lines.map((l, i) => (i === 0 ? { ...l, acceptedQty: 8, rejectedQty: 2, rejectionReason: 'Dents' } : { ...l, acceptedQty: 4 })),
  ...over,
});

function atInspection(pages: ReturnType<typeof perm>[], routes: Route[]) {
  return renderScreen(<Routes><RouterRoute path="/inspection/incoming/:id" element={<IncomingInspectionPage />} /></Routes>, pages,
    routes, '/inspection/incoming/g1');
}

describe('Incoming inspection list', () => {
  it('shows GRNs waiting for inspection by default and inspected ones on request', async () => {
    const { fetch } = renderScreen(<IncomingInspectionsPage />, [perm('incoming-inspection', 'VRW')], [
      ['GET', '/api/incoming-inspections*', paged([{ id: 'g1', number: 'GRN/002/2026-27', status: 'Submitted', grnDate: '2026-12-05',
        poNumber: 'PO/001/2026-27', vendorName: 'Steel Mart', vendorDocNo: null, lineCount: 2, totalQty: 14, createdAt: '',
        inspectionStatus: 'Pending', acceptedQty: 0, rejectedQty: 0 }])],
    ]);
    const link = await screen.findByRole('link', { name: 'GRN/002/2026-27' });
    expect(link).toHaveAttribute('href', '/inspection/incoming/g1');
    expect(within(link.closest('tr')!).getByText('Pending')).toHaveClass('status-pending');
    expect(calls(fetch)).toContain('GET /api/incoming-inspections?status=Pending&page=1&pageSize=25');
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Inspection' }), 'Inspected');
    expect(calls(fetch)).toContain('GET /api/incoming-inspections?status=Inspected&page=1&pageSize=25');
  });
});

describe('Incoming inspection form', () => {
  it('starts from all accepted, computes the rejected quantity and needs a reason', async () => {
    const { fetch } = atInspection([perm('incoming-inspection', 'VRW')], [
      ['GET', '/api/incoming-inspections/g1', grn()], ['PUT', '/api/incoming-inspections/g1', inspected()],
    ]);
    const accepted = await screen.findByRole('spinbutton', { name: 'Accepted RM-1' });
    expect(accepted).toHaveValue(10);
    expect(screen.getByRole('combobox', { name: 'Reason RM-1' })).toBeDisabled();

    await userEvent.clear(accepted);
    await userEvent.type(accepted, '8');
    expect(screen.getByText('RM-1 · Brass rod').closest('tr')).toHaveTextContent('2');
    await userEvent.click(screen.getByRole('button', { name: 'Save inspection' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('RM-1: give the reason');
    expect(calls(fetch).some((c) => c.startsWith('PUT'))).toBe(false);

    await userEvent.type(screen.getByRole('combobox', { name: 'Reason RM-1' }), 'Dents');
    await userEvent.type(screen.getByLabelText('Remarks'), 'Checked');
    await userEvent.click(screen.getByRole('button', { name: 'Save inspection' }));
    expect(await screen.findByRole('status')).toHaveTextContent('Inspection saved');
    expect(body(fetch, 'PUT', '/api/incoming-inspections/g1')).toEqual({
      remarks: 'Checked',
      lines: [
        { goodsReceiptLineId: 'gl1', acceptedQty: 8, rejectedQty: 2, rejectionReason: 'Dents' },
        { goodsReceiptLineId: 'gl2', acceptedQty: 4, rejectedQty: 0, rejectionReason: null },
      ],
    });
    expect(screen.getByRole('button', { name: 'Update inspection' })).toBeInTheDocument();
  });

  it('offers Credit to store once inspected, and locks the result while a credit note is live', async () => {
    atInspection([perm('incoming-inspection', 'VRW'), perm('store-credit-notes', 'VRW')], [
      ['GET', '/api/incoming-inspections/g1', inspected({ creditNotes: [
        { id: 's1', number: 'SCN/001/2026-27', status: 'Draft', date: '2026-12-06', amount: 360, detail: 'Main store' }] })],
    ]);
    expect(await screen.findByRole('link', { name: 'Credit to store' })).toHaveAttribute('href', '/purchase/store-credit-notes/new?grnId=g1');
    expect(screen.getByText(/SCN\/001\/2026-27 is raised against this GRN/)).toBeInTheDocument();
    expect(screen.queryByRole('spinbutton')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /inspection/ })).not.toBeInTheDocument();
    expect(screen.getByText('RM-1 · Brass rod').closest('tr')).toHaveTextContent('Dents');
  });

  it('read-only users see the result without inputs', async () => {
    atInspection([perm('incoming-inspection', 'VR')], [['GET', '/api/incoming-inspections/g1', inspected()]]);
    await screen.findByText('RM-1 · Brass rod');
    expect(screen.queryByRole('spinbutton')).not.toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Credit to store' })).not.toBeInTheDocument();
  });
});

describe('Goods received note: inspection and credit notes', () => {
  it('shows accepted, rejected and in-stores quantities and links the credit notes', async () => {
    renderScreen(<Routes><RouterRoute path="/purchase/grn/:id" element={<GoodsReceiptPage />} /></Routes>,
      [perm('goods-receipts', 'VR'), perm('incoming-inspection', 'VR'), perm('store-credit-notes', 'VRW'), perm('purchase-bills', 'VRW'), perm('debit-notes', 'VRW')], [
        ['GET', '/api/goods-receipts/g1', inspected({ creditNotes: [
          { id: 's1', number: 'SCN/001/2026-27', status: 'Submitted', date: '2026-12-06', amount: 360, detail: 'Main store' }],
          bills: [{ id: 'b1', number: 'PB/001/2026-27', status: 'Draft', date: '2026-12-07', amount: 425, detail: 'INV-101' }],
          debitNotes: [{ id: 'd1', number: 'DN/001/2026-27', status: 'Draft', date: '2026-12-08', amount: 106, detail: 'Dents returned' }] })],
        ['GET', '/api/purchase-orders/po1', { lines: [] }],
      ], '/purchase/grn/g1');
    const row = (await screen.findByText('RM-1 · Brass rod')).closest('tr')!;
    expect(row).toHaveTextContent('Dents');
    expect(screen.getByRole('link', { name: 'Inspection' })).toHaveAttribute('href', '/inspection/incoming/g1');
    expect(screen.getByRole('link', { name: 'Credit to store' })).toHaveAttribute('href', '/purchase/store-credit-notes/new?grnId=g1');
    expect(screen.getByRole('link', { name: 'SCN/001/2026-27' })).toHaveAttribute('href', '/purchase/store-credit-notes/s1');
    expect(screen.getByRole('link', { name: 'Make bill' })).toHaveAttribute('href', '/purchase/bills/new?vendorId=v1&grnId=g1');
    expect(screen.getByRole('link', { name: 'PB/001/2026-27' })).toHaveAttribute('href', '/purchase/bills/b1');
    expect(screen.getByRole('link', { name: 'Return rejected' }))
      .toHaveAttribute('href', '/purchase/debit-notes/new?kind=Rejection&vendorId=v1&grnId=g1');
    expect(screen.getByRole('link', { name: 'DN/001/2026-27' })).toHaveAttribute('href', '/purchase/debit-notes/d1');
  });
});

const scn = (over: Partial<StoreCreditNote> = {}): StoreCreditNote => ({
  id: 's1', number: 'SCN/001/2026-27', status: 'Draft', goodsReceiptId: 'g1', grnNumber: 'GRN/002/2026-27', poNumber: 'PO/001/2026-27',
  vendorId: 'v1', vendorName: 'Steel Mart', storeId: 'st1', storeName: 'Main store', scnDate: '2026-12-06', remarks: null, totalQty: 8,
  totalValue: 360, createdBy: 'Demo Manager', createdAt: '2026-12-06T10:00:00Z', submittedAt: null, cancelledAt: null,
  lines: [{ id: 'sl1', lineNo: 1, goodsReceiptLineId: 'gl1', productId: 'rm', sku: 'RM-1', productName: 'Brass rod', uom: 'KG',
    acceptedQty: 8, creditedQty: 0, pendingQty: 8, quantity: 8, rate: 45, amount: 360 }],
  ...over,
});
const SCN_LOOKUPS: Route[] = [
  ['GET', '/api/store-credit-notes/open-receipts', [{ id: 'g1', number: 'GRN/002/2026-27', grnDate: '2026-12-05', poNumber: 'PO/001/2026-27',
    vendorName: 'Steel Mart', pendingQty: 12 }]],
  ['GET', '/api/store-credit-notes/receipt-lines/g1', [
    { goodsReceiptLineId: 'gl1', lineNo: 1, productId: 'rm', sku: 'RM-1', productName: 'Brass rod', uom: 'KG', acceptedQty: 8, creditedQty: 0, pendingQty: 8, rate: 45 },
    { goodsReceiptLineId: 'gl2', lineNo: 2, productId: 'cn', sku: 'CN-1', productName: 'Connector', uom: 'NOS', acceptedQty: 4, creditedQty: 4, pendingQty: 0, rate: 80 },
  ]],
  ['GET', '/api/stock/stores', [
    { id: 'st0', code: 'FG', name: 'Finished goods', location: null, isDefault: false, isActive: true },
    { id: 'st1', code: 'MAIN', name: 'Main store', location: null, isDefault: true, isActive: true },
  ]],
];
function atScn(route: string, pages: ReturnType<typeof perm>[], routes: Route[]) {
  return renderScreen(<Routes><RouterRoute path="/purchase/store-credit-notes/:id" element={<StoreCreditNotePage />} /></Routes>, pages,
    [...SCN_LOOKUPS, ...routes], route);
}

describe('Store credit notes list', () => {
  it('lists notes with GRN, store and value', async () => {
    renderScreen(<StoreCreditNotesPage />, [perm('store-credit-notes', 'VRW')], [
      ['GET', '/api/store-credit-notes*', paged([{ id: 's1', number: 'SCN/001/2026-27', status: 'Submitted', scnDate: '2026-12-06',
        grnNumber: 'GRN/002/2026-27', vendorName: 'Steel Mart', storeName: 'Main store', totalQty: 8, totalValue: 360, createdAt: '' }])],
    ]);
    const row = (await screen.findByRole('link', { name: 'SCN/001/2026-27' })).closest('tr')!;
    expect(row).toHaveTextContent('Main store');
    expect(row).toHaveTextContent('₹360');
    expect(screen.getByRole('link', { name: 'New store credit note' })).toHaveAttribute('href', '/purchase/store-credit-notes/new');
  });
});

describe('Store credit note form', () => {
  it('opened from a GRN, it fills what is left to credit into the default store', async () => {
    const { fetch } = atScn('/purchase/store-credit-notes/new?grnId=g1', [perm('store-credit-notes', 'VRWUD')], [
      ['POST', '/api/store-credit-notes', scn()], ['GET', '/api/store-credit-notes/s1', scn()],
    ]);
    const qty = await screen.findByRole('spinbutton', { name: 'Quantity RM-1' });
    expect(qty).toHaveValue(8);
    expect(screen.queryByRole('spinbutton', { name: 'Quantity CN-1' })).not.toBeInTheDocument(); // all in already
    expect(await screen.findByRole('combobox', { name: 'Store' })).toHaveValue('st1');
    expect(screen.getByRole('combobox', { name: 'Goods received note' })).toHaveValue('g1');

    await userEvent.clear(qty);
    await userEvent.type(qty, '6');
    expect(screen.getByRole('row', { name: /Total/ })).toHaveTextContent('₹270');
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Store' }), 'st0');
    await userEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByRole('status')).toHaveTextContent('Draft saved');
    expect(body(fetch, 'POST', '/api/store-credit-notes')).toMatchObject({
      goodsReceiptId: 'g1', storeId: 'st0', lines: [{ goodsReceiptLineId: 'gl1', quantity: 6 }],
    });
  });

  it('submits a draft, which then shows the cancel action', async () => {
    const { fetch } = atScn('/purchase/store-credit-notes/s1', [perm('store-credit-notes', 'VRWUD')], [
      ['GET', '/api/store-credit-notes/s1', scn()],
      ['POST', '/api/store-credit-notes/s1/submit', scn({ status: 'Submitted', submittedAt: '2026-12-06T11:00:00Z' })],
    ]);
    expect(await screen.findByRole('spinbutton', { name: 'Quantity RM-1' })).toHaveValue(8);
    await userEvent.click(screen.getByRole('button', { name: 'Submit' }));
    expect(await screen.findByRole('status')).toHaveTextContent('in stock');
    expect(calls(fetch)).toContain('POST /api/store-credit-notes/s1/submit');
    expect(screen.queryByRole('button', { name: 'Save draft' })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Cancel note' })).toBeInTheDocument();
    expect(screen.getByText('RM-1 · Brass rod').closest('tr')).toHaveTextContent('₹360');
  });

  it('cancels a submitted note after confirmation and shows refusals', async () => {
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    atScn('/purchase/store-credit-notes/s1', [perm('store-credit-notes', 'VRWUD')], [
      ['GET', '/api/store-credit-notes/s1', scn({ status: 'Submitted' })],
      ['POST', '/api/store-credit-notes/s1/cancel', jsonResponse({ title: 'Insufficient stock of RM-1 in Main store.' }, 400)],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Cancel note' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Insufficient stock of RM-1');
  });

  it('managers (no delete) cannot cancel', async () => {
    atScn('/purchase/store-credit-notes/s1', [perm('store-credit-notes', 'VRWU')], [['GET', '/api/store-credit-notes/s1', scn({ status: 'Submitted' })]]);
    await screen.findByText('RM-1 · Brass rod');
    expect(screen.queryByRole('button', { name: 'Cancel note' })).not.toBeInTheDocument();
  });
});
