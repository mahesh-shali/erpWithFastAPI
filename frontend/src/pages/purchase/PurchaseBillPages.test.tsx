import { screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Route as RouterRoute, Routes } from 'react-router-dom';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { BillableLine, PurchaseBill, Vendor } from '../../api/client';
import { calls, jsonResponse, mockApi, perm, renderScreen, type Route } from '../../test/utils';
import { PurchaseBillPage, PurchaseBillsPage } from './PurchaseBillPages';

afterEach(() => vi.restoreAllMocks());

const body = (spy: ReturnType<typeof mockApi>, method: string, url: string) =>
  JSON.parse(String(spy.mock.calls.find(([u, i]) => String(u) === url && i?.method === method)![1]!.body));
const paged = <T,>(items: T[]) => ({ items, page: 1, pageSize: 25, total: items.length });

const vendor: Vendor = {
  id: 'v1', name: 'Steel Mart', contactPerson: null, email: null, phone: null, taxId: '29ABCDE1234F1Z5', pan: null, address: null, city: null,
  state: 'Karnataka', postalCode: null, country: null, paymentTermsDays: 30, bankName: null, bankAccountNo: null, bankIfsc: null, notes: null,
} as Vendor;

/** Two GRNs of the vendor: g1 (8 × RM-1 at 50 less 10 %) and g2 (5 × CN-1 at 80), GST 18 %. */
const billable: BillableLine[] = [
  { goodsReceiptLineId: 'gl1', goodsReceiptId: 'g1', grnNumber: 'GRN/001/2026-27', grnDate: '2026-12-05', poNumber: 'PO/001/2026-27',
    productId: 'rm', sku: 'RM-1', productName: 'Brass rod', uom: 'KG', hsnCode: null, acceptedQty: 8, billedQty: 0, pendingQty: 8,
    rate: 50, discountPercent: 10, taxRate: 18 },
  { goodsReceiptLineId: 'gl2', goodsReceiptId: 'g2', grnNumber: 'GRN/002/2026-27', grnDate: '2026-12-06', poNumber: 'PO/002/2026-27',
    productId: 'cn', sku: 'CN-1', productName: 'Connector', uom: 'NOS', hsnCode: null, acceptedQty: 5, billedQty: 0, pendingQty: 5,
    rate: 80, discountPercent: 0, taxRate: 18 },
];

const bill = (over: Partial<PurchaseBill> = {}): PurchaseBill => ({
  id: 'b1', number: 'PB/001/2026-27', status: 'Draft', vendorId: 'v1', vendorName: 'Steel Mart', vendorState: 'Karnataka',
  vendorTaxId: '29ABCDE1234F1Z5', billDate: '2026-12-07', vendorInvoiceNo: 'INV-101', vendorInvoiceDate: '2026-12-07', dueDate: '2027-01-06',
  remarks: null, grossTotal: 400, discountTotal: 40, subTotal: 360, freight: 0, packingForwarding: 0, insurance: 0, taxableTotal: 360,
  chargesTax: 0, taxTotal: 64.8, otherCharges: 0, roundOff: 0.2, grandTotal: 425, isInterState: false,
  amountInWords: 'Rupees Four Hundred Twenty Five Only', createdBy: 'Demo Manager', createdAt: '2026-12-07T10:00:00Z', submittedAt: null,
  cancelledAt: null,
  lines: [{ id: 'bl1', lineNo: 1, goodsReceiptLineId: 'gl1', goodsReceiptId: 'g1', grnNumber: 'GRN/001/2026-27', poNumber: 'PO/001/2026-27',
    productId: 'rm', sku: 'RM-1', productName: 'Brass rod', uom: 'KG', hsnCode: null, acceptedQty: 8, billedQty: 0, pendingQty: 8,
    quantity: 8, poRate: 50, rate: 50, discountPercent: 10, taxRate: 18, amount: 360, taxAmount: 64.8, debitedAmount: 0 }],
  debitNotes: [],
  ...over,
});

function at(route: string, pages: ReturnType<typeof perm>[], routes: Route[]) {
  return renderScreen(<Routes><RouterRoute path="/purchase/bills/:id" element={<PurchaseBillPage />} /></Routes>, pages, [
    ['GET', '/api/purchase/lookups/vendors', [vendor]],
    ['GET', '/api/purchase-bills/billable?vendorId=v1', billable],
    ...routes,
  ], route);
}

describe('Purchase bills list', () => {
  it('lists bills with the vendor invoice and amount', async () => {
    renderScreen(<PurchaseBillsPage />, [perm('purchase-bills', 'VRW')], [
      ['GET', '/api/purchase-bills*', paged([{ id: 'b1', number: 'PB/001/2026-27', status: 'Submitted', billDate: '2026-12-07',
        vendorName: 'Steel Mart', vendorInvoiceNo: 'INV-101', vendorInvoiceDate: '2026-12-07', dueDate: null, lineCount: 1,
        grandTotal: 425, createdAt: '' }])],
    ]);
    const row = (await screen.findByRole('link', { name: 'PB/001/2026-27' })).closest('tr')!;
    expect(row).toHaveTextContent('INV-101');
    expect(row).toHaveTextContent('₹425');
    expect(screen.getByRole('link', { name: 'New purchase bill' })).toHaveAttribute('href', '/purchase/bills/new');
  });
});

describe('Purchase bill form', () => {
  it('opened from a GRN, it fills only that GRN and totals like the order', async () => {
    const { fetch } = at('/purchase/bills/new?vendorId=v1&grnId=g1', [perm('purchase-bills', 'VRWUD')], [
      ['POST', '/api/purchase-bills', bill()], ['GET', '/api/purchase-bills/b1', bill()],
    ]);
    const qtyA = await screen.findByRole('spinbutton', { name: 'Quantity RM-1 GRN/001/2026-27' });
    expect(qtyA).toHaveValue(8);
    expect(screen.getByRole('spinbutton', { name: 'Quantity CN-1 GRN/002/2026-27' })).toHaveValue(null);
    expect(await screen.findByText('Blank = invoice date + 30 days')).toBeInTheDocument();
    // 8 × 50 less 10 % = 360, GST 64.80 → 424.80 → 425
    expect(screen.getByRole('row', { name: /Grand total/ })).toHaveTextContent('₹425');

    await userEvent.type(screen.getByLabelText('Vendor invoice no.'), 'INV-101');
    const rate = screen.getByRole('spinbutton', { name: 'Rate RM-1 GRN/001/2026-27' });
    await userEvent.clear(rate);
    await userEvent.type(rate, '52');
    expect(screen.getByText(/^P.O. ₹50/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Save draft' }));

    expect(await screen.findByRole('status')).toHaveTextContent('Draft saved');
    expect(body(fetch, 'POST', '/api/purchase-bills')).toMatchObject({
      vendorId: 'v1', vendorInvoiceNo: 'INV-101', dueDate: null,
      lines: [{ goodsReceiptLineId: 'gl1', quantity: 8, rate: 52, discountPercent: 10, taxRate: 18 }],
    });
  });

  it('without a GRN it fills everything pending and adds GST on freight', async () => {
    at('/purchase/bills/new?vendorId=v1', [perm('purchase-bills', 'VRW')], []);
    expect(await screen.findByRole('spinbutton', { name: 'Quantity CN-1 GRN/002/2026-27' })).toHaveValue(5);
    await userEvent.clear(screen.getByLabelText('Freight'));
    await userEvent.type(screen.getByLabelText('Freight'), '100');
    // 360 + 400 + 100 freight; GST 64.80 + 72 + 18 → 1014.80 → 1015
    expect(screen.getByRole('row', { name: /Grand total/ })).toHaveTextContent('₹1,015');
  });

  it('refuses to save with every quantity cleared', async () => {
    const { fetch } = at('/purchase/bills/new?vendorId=v1&grnId=g1', [perm('purchase-bills', 'VRW')], []);
    const qty = await screen.findByRole('spinbutton', { name: 'Quantity RM-1 GRN/001/2026-27' });
    await userEvent.clear(qty);
    await userEvent.type(screen.getByLabelText('Vendor invoice no.'), 'INV-1');
    await userEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('at least one item');
    expect(calls(fetch).some((c) => c.startsWith('POST'))).toBe(false);
  });

  it('submits a draft, which then shows CGST / SGST and the cancel action', async () => {
    const { fetch } = at('/purchase/bills/b1', [perm('purchase-bills', 'VRWUD')], [
      ['GET', '/api/purchase-bills/b1', bill()],
      ['POST', '/api/purchase-bills/b1/submit', bill({ status: 'Submitted', submittedAt: '2026-12-07T11:00:00Z' })],
    ]);
    expect(await screen.findByRole('spinbutton', { name: 'Quantity RM-1 GRN/001/2026-27' })).toHaveValue(8);
    await userEvent.click(screen.getByRole('button', { name: 'Submit' }));
    expect(await screen.findByRole('status')).toHaveTextContent('booked');
    expect(calls(fetch)).toContain('POST /api/purchase-bills/b1/submit');
    expect(screen.queryByRole('button', { name: 'Save draft' })).not.toBeInTheDocument();
    expect(screen.getByRole('row', { name: /CGST/ })).toHaveTextContent('₹32.40');
    expect(screen.getByRole('row', { name: /SGST/ })).toHaveTextContent('₹32.40');
    expect(screen.getByText('Rupees Four Hundred Twenty Five Only')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Cancel bill' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Debit note' })).not.toBeInTheDocument(); // no debit-notes right here
  });

  it('a submitted bill offers a rate-difference debit note and lists its notes', async () => {
    at('/purchase/bills/b1', [perm('purchase-bills', 'VR'), perm('debit-notes', 'VRW')], [
      ['GET', '/api/purchase-bills/b1', bill({ status: 'Submitted', debitNotes: [
        { id: 'd1', number: 'DN/002/2026-27', status: 'Submitted', date: '2026-12-08', amount: 47, detail: 'Billed above the agreed rate' }] })],
    ]);
    expect(await screen.findByRole('link', { name: 'Debit note' }))
      .toHaveAttribute('href', '/purchase/debit-notes/new?kind=Rate%20Difference&vendorId=v1&billId=b1');
    expect(screen.getByRole('link', { name: 'DN/002/2026-27' })).toHaveAttribute('href', '/purchase/debit-notes/d1');
  });

  it('shows the server refusal (invoice already booked)', async () => {
    at('/purchase/bills/new?vendorId=v1', [perm('purchase-bills', 'VRW')], [
      ['POST', '/api/purchase-bills', jsonResponse({ title: 'Vendor invoice INV-101 is already booked on PB/001/2026-27.' }, 409)],
    ]);
    await screen.findByRole('spinbutton', { name: 'Quantity RM-1 GRN/001/2026-27' });
    await userEvent.type(screen.getByLabelText('Vendor invoice no.'), 'INV-101');
    await userEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('already booked on PB/001/2026-27');
  });

  it('managers (no delete) cannot cancel; IGST for another state', async () => {
    at('/purchase/bills/b1', [perm('purchase-bills', 'VRWU')], [
      ['GET', '/api/purchase-bills/b1', bill({ status: 'Submitted', isInterState: true })],
    ]);
    await screen.findByText('RM-1 · Brass rod');
    expect(screen.queryByRole('button', { name: 'Cancel bill' })).not.toBeInTheDocument();
    expect(screen.getByRole('row', { name: /IGST/ })).toHaveTextContent('₹64.80');
  });
});
