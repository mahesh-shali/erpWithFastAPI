import { screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Route as RouterRoute, Routes } from 'react-router-dom';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { ItemLookup, Store, SubcontractChallan, SubcontractOrder } from '../../api/client';
import { calls, mockApi, perm, renderScreen, type Route } from '../../test/utils';
import { SubcontractChallanPage, SubcontractChallansPage, SubcontractOrderPage, SubcontractOrdersPage } from './SubcontractPages';

afterEach(() => vi.restoreAllMocks());

const body = (spy: ReturnType<typeof mockApi>, method: string, url: string) =>
  JSON.parse(String(spy.mock.calls.find(([u, i]) => String(u) === url && i?.method === method)![1]!.body));
const paged = <T,>(items: T[]) => ({ items, page: 1, pageSize: 25, total: items.length });

const stores: Store[] = [
  { id: 's1', code: 'MAIN', name: 'Main Store', location: null, isDefault: true, isActive: true },
  { id: 's2', code: 'RM', name: 'Raw material store', location: null, isDefault: false, isActive: true },
];
const items: ItemLookup[] = [
  { id: 'rm', sku: 'RM-1', name: 'Brass rod', uom: 'KG', stockQuantity: 100, unitPrice: 20 },
  { id: 'pl', sku: 'PL-1', name: 'Plated bush', uom: 'NOS', stockQuantity: 0, unitPrice: 90 },
];

/** SPO/… for 10 × PL-1 plated at 30; 20 kg RM-1 (₹400) sent so far. */
const order = (over: Partial<SubcontractOrder> = {}): SubcontractOrder => ({
  id: 'po1', number: 'PO/004/2026-27', vendorId: 'v1', vendorName: 'Shine Platers', poDate: '2026-12-01', deliveryDate: null,
  status: 'Pending', approvalStatus: 'Authorized', grandTotal: 354, materialValue: 400, canSendMaterial: true,
  lines: [{ purchaseOrderLineId: 'pol1', lineNo: 1, productId: 'pl', sku: 'PL-1', productName: 'Plated bush', uom: 'NOS', quantity: 10,
    rate: 30, receivedQty: 0, pending: 10, materialValue: 400, materialRate: 40,
    materials: [{ productId: 'rm', sku: 'RM-1', productName: 'Brass rod', uom: 'KG', sentQty: 20, value: 400 }] }],
  challans: [{ id: 'c1', number: 'SC/001/2026-27', status: 'Submitted', date: '2026-12-02', amount: 400, detail: 'Main Store' }],
  receipts: [],
  ...over,
});

const challan = (over: Partial<SubcontractChallan> = {}): SubcontractChallan => ({
  id: 'c1', number: 'SC/001/2026-27', status: 'Draft', purchaseOrderId: 'po1', poNumber: 'PO/004/2026-27', vendorId: 'v1',
  vendorName: 'Shine Platers', storeId: 's1', storeName: 'Main Store', challanDate: '2026-12-02', vehicleNo: 'KA 01 AB 1234', remarks: null,
  totalQty: 20, totalValue: 0, createdBy: 'Demo Manager', createdAt: '2026-12-02T10:00:00Z', submittedAt: null, cancelledAt: null,
  lines: [{ id: 'cl1', lineNo: 1, purchaseOrderLineId: 'pol1', forSku: 'PL-1', forName: 'Plated bush', productId: 'rm', sku: 'RM-1',
    productName: 'Brass rod', uom: 'KG', quantity: 20, inStore: 100, rate: 0, amount: 0, remarks: 'for plating' }],
  ...over,
});

const openOrders = ['GET', '/api/subcontract-orders?open=true&pageSize=100', paged([{
  id: 'po1', number: 'PO/004/2026-27', vendorName: 'Shine Platers', poDate: '2026-12-01', deliveryDate: null, status: 'Pending',
  approvalStatus: 'Authorized', orderedQty: 10, receivedQty: 0, materialValue: 0, challanCount: 0, canSendMaterial: true, createdAt: '',
}])] as Route;

function challanAt(route: string, pages: ReturnType<typeof perm>[], routes: Route[]) {
  return renderScreen(<Routes><RouterRoute path="/purchase/subcontract-challans/:id" element={<SubcontractChallanPage />} /></Routes>, pages, [
    ['GET', '/api/stock/stores', stores], ['GET', '/api/stock/items*', items], openOrders,
    ['GET', '/api/subcontract-orders/po1', order()],
    ...routes,
  ], route);
}

describe('Subcontract orders', () => {
  it('lists subcontract P.O.s with the material sent, and filters to open ones', async () => {
    const { fetch } = renderScreen(<SubcontractOrdersPage />, [perm('subcontract-orders', 'VR'), perm('purchase-orders', 'VRW')], [
      ['GET', '/api/subcontract-orders*', paged([{ id: 'po1', number: 'PO/004/2026-27', vendorName: 'Shine Platers', poDate: '2026-12-01',
        deliveryDate: null, status: 'Pending', approvalStatus: 'Authorized', orderedQty: 10, receivedQty: 4, materialValue: 400, challanCount: 1,
        canSendMaterial: true, createdAt: '' }])],
    ]);
    const row = (await screen.findByRole('link', { name: 'PO/004/2026-27' })).closest('tr')!;
    expect(row).toHaveTextContent('Shine Platers');
    expect(row).toHaveTextContent('₹400');
    expect(screen.getByRole('link', { name: 'PO/004/2026-27' })).toHaveAttribute('href', '/purchase/subcontract-orders/po1');
    await userEvent.click(screen.getByRole('checkbox', { name: 'Only open orders' }));
    expect(calls(fetch)).toContain('GET /api/subcontract-orders?open=true&page=1&pageSize=100');
    expect(screen.getByRole('link', { name: 'New subcontract order' })).toHaveAttribute('href', '/purchase/orders/new?type=Subcontract');
  });

  it('shows each processed item with the material sent for it, and links the challans', async () => {
    renderScreen(<Routes><RouterRoute path="/purchase/subcontract-orders/:id" element={<SubcontractOrderPage />} /></Routes>,
      [perm('subcontract-orders', 'VR'), perm('subcontract-challans', 'VRW'), perm('goods-receipts', 'VRW')],
      [['GET', '/api/subcontract-orders/po1', order()]], '/purchase/subcontract-orders/po1');
    const line = (await screen.findByText('PL-1 · Plated bush')).closest('tr')!;
    expect(line).toHaveTextContent('RM-1 · 20 KG (₹400.00)');
    expect(line).toHaveTextContent('40.00');
    expect(screen.getByRole('link', { name: 'SC/001/2026-27' })).toHaveAttribute('href', '/purchase/subcontract-challans/c1');
    expect(screen.getByRole('link', { name: 'Send material' })).toHaveAttribute('href', '/purchase/subcontract-challans/new?poId=po1');
    expect(screen.getByRole('link', { name: 'Receive goods' })).toHaveAttribute('href', '/purchase/grn/new?poId=po1');
    expect(screen.getByText('Nothing received yet.')).toBeInTheDocument();
  });

  it('a closed order offers no more challans', async () => {
    renderScreen(<Routes><RouterRoute path="/purchase/subcontract-orders/:id" element={<SubcontractOrderPage />} /></Routes>,
      [perm('subcontract-orders', 'VR'), perm('subcontract-challans', 'VRW')],
      [['GET', '/api/subcontract-orders/po1', order({ status: 'Completed', canSendMaterial: false })]], '/purchase/subcontract-orders/po1');
    expect(await screen.findByText('PL-1 · Plated bush')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Send material' })).toBeNull();
  });
});

describe('Subcontract challans', () => {
  it('lists challans and filters by status', async () => {
    const { fetch } = renderScreen(<SubcontractChallansPage />, [perm('subcontract-challans', 'VRW')], [
      ['GET', '/api/subcontract-challans*', paged([{ id: 'c1', number: 'SC/001/2026-27', status: 'Submitted', challanDate: '2026-12-02',
        poNumber: 'PO/004/2026-27', vendorName: 'Shine Platers', storeName: 'Main Store', totalQty: 20, totalValue: 400, createdAt: '' }])],
    ]);
    const row = (await screen.findByRole('link', { name: 'SC/001/2026-27' })).closest('tr')!;
    expect(row).toHaveTextContent('PO/004/2026-27');
    expect(row).toHaveTextContent('₹400');
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Status' }), 'Draft');
    expect(calls(fetch)).toContain('GET /api/subcontract-challans?status=Draft&page=1&pageSize=25');
    expect(screen.getByRole('link', { name: 'New challan' })).toHaveAttribute('href', '/purchase/subcontract-challans/new');
  });

  it('opened from an order, it sends a material for one of its processed items', async () => {
    const { fetch } = challanAt('/purchase/subcontract-challans/new?poId=po1', [perm('subcontract-challans', 'VRWUD')], [
      ['POST', '/api/subcontract-challans', challan()], ['GET', '/api/subcontract-challans/c1', challan()],
    ]);
    expect(await screen.findAllByRole('option', { name: 'PL-1 · Plated bush' })).toHaveLength(2);
    expect(screen.getByRole('combobox', { name: 'Subcontract order' })).toHaveValue('po1');
    expect(screen.getByRole('combobox', { name: 'For line 1' })).toHaveValue('pol1');
    expect(screen.getByRole('combobox', { name: 'From store' })).toHaveValue('s1');
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Material line 1' }), 'rm');
    expect(screen.getByText('100 on hand')).toBeInTheDocument();
    await userEvent.type(screen.getByRole('spinbutton', { name: 'Quantity line 1' }), '20');
    await userEvent.type(screen.getByLabelText('Remarks line 1'), 'for plating');
    await userEvent.type(screen.getByLabelText('Vehicle no.'), 'KA 01 AB 1234');
    await userEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByRole('status')).toHaveTextContent('Draft saved');
    expect(body(fetch, 'POST', '/api/subcontract-challans')).toEqual({
      purchaseOrderId: 'po1', storeId: 's1', challanDate: expect.any(String), vehicleNo: 'KA 01 AB 1234', remarks: null,
      lines: [{ purchaseOrderLineId: 'pol1', productId: 'rm', quantity: 20, remarks: 'for plating' }],
    });
    expect(screen.getByRole('button', { name: 'Submit' })).toBeInTheDocument();
  });

  it('refuses to save without a material', async () => {
    const { fetch } = challanAt('/purchase/subcontract-challans/new?poId=po1', [perm('subcontract-challans', 'VRW')], []);
    expect(await screen.findAllByRole('option', { name: 'PL-1 · Plated bush' })).toHaveLength(2);
    await userEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Choose a material');
    expect(calls(fetch)).not.toContain('POST /api/subcontract-challans');
  });

  it('a draft can be edited, submitted or deleted', async () => {
    const { fetch } = challanAt('/purchase/subcontract-challans/c1', [perm('subcontract-challans', 'VRWUD')], [
      ['GET', '/api/subcontract-challans/c1', challan()],
      ['POST', '/api/subcontract-challans/c1/submit', challan({ status: 'Submitted', totalValue: 400,
        lines: [{ ...challan().lines[0], rate: 20, amount: 400 }] })],
    ]);
    expect(await screen.findByRole('spinbutton', { name: 'Quantity line 1' })).toHaveValue(20);
    expect(screen.getByRole('combobox', { name: 'Material line 1' })).toHaveValue('rm');
    expect(screen.getByText('100 in Main Store')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Delete draft' })).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Submit' }));
    expect(await screen.findByRole('status')).toHaveTextContent('The material is out of stock');
    expect(calls(fetch)).toContain('POST /api/subcontract-challans/c1/submit');
    const row = screen.getByText('RM-1 · Brass rod').closest('tr')!;
    expect(row).toHaveTextContent('PL-1 · Plated bush');
    expect(row).toHaveTextContent('₹400');
    expect(screen.queryByRole('button', { name: 'Save draft' })).toBeNull();
    expect(screen.getByRole('button', { name: 'Cancel challan' })).toBeInTheDocument();
  });

  it('without the delete right a submitted challan can\'t be cancelled', async () => {
    challanAt('/purchase/subcontract-challans/c1', [perm('subcontract-challans', 'VRWU'), perm('subcontract-orders', 'VR')], [
      ['GET', '/api/subcontract-challans/c1', challan({ status: 'Submitted', totalValue: 400 })],
    ]);
    expect(await screen.findByRole('link', { name: 'PO/004/2026-27' })).toHaveAttribute('href', '/purchase/subcontract-orders/po1');
    expect(screen.queryByRole('button', { name: 'Cancel challan' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Submit' })).toBeNull();
  });
});
