import { screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Route as RouterRoute, Routes } from 'react-router-dom';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { DebitableLine, DebitNote, Vendor } from '../../api/client';
import { calls, jsonResponse, mockApi, perm, renderScreen, type Route } from '../../test/utils';
import { DebitNotePage, DebitNotesPage } from './DebitNotePages';

afterEach(() => vi.restoreAllMocks());

const body = (spy: ReturnType<typeof mockApi>, method: string, url: string) =>
  JSON.parse(String(spy.mock.calls.find(([u, i]) => String(u) === url && i?.method === method)![1]!.body));
const paged = <T,>(items: T[]) => ({ items, page: 1, pageSize: 25, total: items.length });

const vendor = { id: 'v1', name: 'Steel Mart', taxId: '29ABCDE1234F1Z5', state: 'Karnataka', paymentTermsDays: 30 } as Vendor;

/** 2 × RM-1 rejected on GRN g1 ("Dents", PO 50 less 10 %), 1 × CN-1 rejected on GRN g2 (80). */
const rejected: DebitableLine[] = [
  { sourceLineId: 'gl1', sourceDocumentId: 'g1', sourceNumber: 'GRN/001/2026-27', sourceDate: '2026-12-05', detail: 'Dents', productId: 'rm',
    sku: 'RM-1', productName: 'Brass rod', uom: 'KG', available: 2, rate: 50, discountPercent: 10, taxRate: 18, amountLeft: 0 },
  { sourceLineId: 'gl2', sourceDocumentId: 'g2', sourceNumber: 'GRN/002/2026-27', sourceDate: '2026-12-06', detail: 'Wrong size', productId: 'cn',
    sku: 'CN-1', productName: 'Connector', uom: 'NOS', available: 1, rate: 80, discountPercent: 0, taxRate: 18, amountLeft: 0 },
];
/** Bill b1 billed 8 × RM-1 at 50 less 10 % = 360. */
const billLines: DebitableLine[] = [
  { sourceLineId: 'bl1', sourceDocumentId: 'b1', sourceNumber: 'PB/001/2026-27', sourceDate: '2026-12-07', detail: 'INV-101', productId: 'rm',
    sku: 'RM-1', productName: 'Brass rod', uom: 'KG', available: 8, rate: 50, discountPercent: 10, taxRate: 18, amountLeft: 360 },
];

const note = (over: Partial<DebitNote> = {}): DebitNote => ({
  id: 'd1', number: 'DN/001/2026-27', kind: 'Rejection', status: 'Draft', vendorId: 'v1', vendorName: 'Steel Mart', vendorState: 'Karnataka',
  vendorTaxId: '29ABCDE1234F1Z5', noteDate: '2026-12-08', reason: 'Rejected at inspection', remarks: null, subTotal: 90, taxTotal: 16.2,
  roundOff: -0.2, grandTotal: 106, isInterState: false, amountInWords: 'Rupees One Hundred Six Only', createdBy: 'Demo Manager',
  createdAt: '2026-12-08T10:00:00Z', submittedAt: null, cancelledAt: null,
  lines: [{ id: 'dl1', lineNo: 1, sourceLineId: 'gl1', sourceDocumentId: 'g1', sourceNumber: 'GRN/001/2026-27', productId: 'rm', sku: 'RM-1',
    productName: 'Brass rod', uom: 'KG', quantity: 2, rate: 50, discountPercent: 10, taxRate: 18, amount: 90, taxAmount: 16.2 }],
  ...over,
});

function at(route: string, pages: ReturnType<typeof perm>[], routes: Route[]) {
  return renderScreen(<Routes><RouterRoute path="/purchase/debit-notes/:id" element={<DebitNotePage />} /></Routes>, pages, [
    ['GET', '/api/purchase/lookups/vendors', [vendor]],
    ['GET', '/api/debit-notes/debitable?vendorId=v1&kind=Rejection', rejected],
    ['GET', '/api/debit-notes/debitable?vendorId=v1&kind=Rate+Difference', billLines],
    ...routes,
  ], route);
}

describe('Debit notes list', () => {
  it('lists notes with kind, reason and amount, and filters by kind', async () => {
    const { fetch } = renderScreen(<DebitNotesPage />, [perm('debit-notes', 'VRW')], [
      ['GET', '/api/debit-notes*', paged([{ id: 'd1', number: 'DN/001/2026-27', kind: 'Rejection', status: 'Submitted', noteDate: '2026-12-08',
        vendorName: 'Steel Mart', reason: 'Rejected at inspection', lineCount: 1, grandTotal: 106, createdAt: '' }])],
    ]);
    const row = (await screen.findByRole('link', { name: 'DN/001/2026-27' })).closest('tr')!;
    expect(row).toHaveTextContent('Rejected at inspection');
    expect(row).toHaveTextContent('₹106');
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Kind' }), 'Rate Difference');
    expect(calls(fetch)).toContain('GET /api/debit-notes?kind=Rate+Difference&page=1&pageSize=25');
    expect(screen.getByRole('link', { name: 'New debit note' })).toHaveAttribute('href', '/purchase/debit-notes/new');
  });
});

describe('Debit note form', () => {
  it('opened from a GRN, it returns that GRN\'s rejected quantity at the PO rate', async () => {
    const { fetch } = at('/purchase/debit-notes/new?kind=Rejection&vendorId=v1&grnId=g1', [perm('debit-notes', 'VRWUD')], [
      ['POST', '/api/debit-notes', note()], ['GET', '/api/debit-notes/d1', note()],
    ]);
    expect(await screen.findByRole('spinbutton', { name: 'Quantity RM-1 GRN/001/2026-27' })).toHaveValue(2);
    expect(screen.getByRole('spinbutton', { name: 'Quantity CN-1 GRN/002/2026-27' })).toHaveValue(null);
    expect(screen.getByRole('spinbutton', { name: 'Rate RM-1 GRN/001/2026-27' })).toHaveValue(50);
    expect(screen.getByText(/Dents/)).toBeInTheDocument();
    // 2 × 50 less 10 % = 90 + GST 16.20 → 106
    expect(screen.getByRole('row', { name: /Total debit/ })).toHaveTextContent('₹106');

    await userEvent.type(screen.getByLabelText('Reason'), 'Rejected at inspection');
    await userEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByRole('status')).toHaveTextContent('Draft saved');
    expect(body(fetch, 'POST', '/api/debit-notes')).toEqual({
      vendorId: 'v1', kind: 'Rejection', noteDate: expect.any(String), reason: 'Rejected at inspection', remarks: null,
      lines: [{ sourceLineId: 'gl1', quantity: 2, rate: 50 }],
    });
  });

  it('a rate difference starts from the bill with the difference to enter', async () => {
    const { fetch } = at('/purchase/debit-notes/new?kind=Rate%20Difference&vendorId=v1&billId=b1', [perm('debit-notes', 'VRW')], [
      ['POST', '/api/debit-notes', note({ kind: 'Rate Difference' })], ['GET', '/api/debit-notes/d1', note({ kind: 'Rate Difference' })],
    ]);
    expect(await screen.findByRole('spinbutton', { name: 'Quantity RM-1 PB/001/2026-27' })).toHaveValue(8);
    expect(screen.getByText(/₹360.00 left/)).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText('Reason'), 'Billed above the agreed rate');
    await userEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('RM-1: enter the difference per unit');
    expect(calls(fetch).some((c) => c.startsWith('POST'))).toBe(false);

    await userEvent.type(screen.getByRole('spinbutton', { name: 'Difference RM-1 PB/001/2026-27' }), '5');
    // 8 × 5 = 40 (no discount on a difference) + GST 7.20 → 47
    expect(screen.getByRole('row', { name: /Total debit/ })).toHaveTextContent('₹47');
    await userEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByRole('status')).toHaveTextContent('Draft saved');
    expect(body(fetch, 'POST', '/api/debit-notes')).toMatchObject({ kind: 'Rate Difference', lines: [{ sourceLineId: 'bl1', quantity: 8, rate: 5 }] });
  });

  it('switching the kind lists the other lines', async () => {
    at('/purchase/debit-notes/new?vendorId=v1', [perm('debit-notes', 'VRW')], []);
    expect(await screen.findByRole('spinbutton', { name: 'Quantity CN-1 GRN/002/2026-27' })).toHaveValue(1); // all pending
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Kind' }), 'Rate Difference');
    expect(await screen.findByRole('spinbutton', { name: 'Quantity RM-1 PB/001/2026-27' })).toHaveValue(null);
    expect(screen.queryByRole('spinbutton', { name: 'Quantity CN-1 GRN/002/2026-27' })).not.toBeInTheDocument();
  });

  it('submits a draft, which then shows CGST / SGST and the cancel action', async () => {
    const { fetch } = at('/purchase/debit-notes/d1', [perm('debit-notes', 'VRWUD')], [
      ['GET', '/api/debit-notes/d1', note()],
      ['POST', '/api/debit-notes/d1/submit', note({ status: 'Submitted', submittedAt: '2026-12-08T11:00:00Z' })],
    ]);
    expect(await screen.findByRole('spinbutton', { name: 'Quantity RM-1 GRN/001/2026-27' })).toHaveValue(2);
    await userEvent.click(screen.getByRole('button', { name: 'Submit' }));
    expect(await screen.findByRole('status')).toHaveTextContent('vendor is debited');
    expect(calls(fetch)).toContain('POST /api/debit-notes/d1/submit');
    expect(screen.getByRole('row', { name: /CGST/ })).toHaveTextContent('₹8.10');
    expect(screen.getByText('Rupees One Hundred Six Only')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Cancel note' })).toBeInTheDocument();
  });

  it('shows the server refusal on submit', async () => {
    at('/purchase/debit-notes/d1', [perm('debit-notes', 'VRWU')], [
      ['GET', '/api/debit-notes/d1', note()],
      ['POST', '/api/debit-notes/d1/submit', jsonResponse({ title: 'Only 1 more of RM-1 can be returned (1 of 2 rejected already returned).' }, 400)],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Submit' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Only 1 more of RM-1');
  });

  it('managers (no delete) cannot cancel', async () => {
    at('/purchase/debit-notes/d1', [perm('debit-notes', 'VRWU')], [['GET', '/api/debit-notes/d1', note({ status: 'Submitted' })]]);
    await screen.findByText('RM-1 · Brass rod');
    expect(screen.queryByRole('button', { name: 'Cancel note' })).not.toBeInTheDocument();
  });
});
