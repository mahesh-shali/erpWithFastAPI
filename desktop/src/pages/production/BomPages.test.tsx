import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Route as RouterRoute, Routes } from 'react-router-dom';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { Bom, BomSummary, Process } from '../../api/client';
import { calls, perm, renderScreen, type Route } from '../../test/utils';
import { BomPage, BomsPage, bomLineAmount, bomOperationCost } from './BomPages';
import { WorkOrderPage } from './WorkOrderPages';

afterEach(() => vi.restoreAllMocks());

const paged = <T,>(items: T[]) => ({ items, page: 1, pageSize: 25, total: items.length });
const items = [
  { id: 'fg', sku: 'BR-1', name: 'Bracket', uom: 'NOS', stockQuantity: 0, unitPrice: 900, itemType: 'Finished Good', standardCost: 0 },
  { id: 'pl', sku: 'PL-1', name: 'Plate', uom: 'KG', stockQuantity: 50, unitPrice: 60, itemType: 'Raw Material', standardCost: 50 },
  { id: 'bo', sku: 'BO-1', name: 'Bolt', uom: 'NOS', stockQuantity: 500, unitPrice: 3, itemType: 'Consumable', standardCost: 2 },
];
const processes: Process[] = [
  { id: 'cut', code: 'CUT', name: 'Cutting', kind: 'In-house', hourlyRate: 600, description: null, isActive: true, bomCount: 0 },
  { id: 'ht', code: 'HT', name: 'Heat treatment', kind: 'Subcontract', hourlyRate: 0, description: null, isActive: false, bomCount: 0 },
];
const LOOKUPS: Route[] = [['GET', '/api/stock/items', items], ['GET', '/api/processes', processes], ['GET', '/api/stock/stores', []]];
const body = (spy: ReturnType<typeof renderScreen>['fetch'], method: string, url: string) =>
  JSON.parse(String(spy.mock.calls.find(([u, i]) => String(u) === url && i?.method === method)![1]!.body));

const bom = (over: Partial<Bom> = {}): Bom => ({
  id: 'b1', productId: 'fg', sku: 'BR-1', productName: 'Bracket', uom: 'NOS', itemType: 'Finished Good', revision: 1, status: 'Draft',
  outputQuantity: 1, remarks: null, createdBy: 'Demo Admin', createdAt: '2026-12-10T05:00:00Z', activatedAt: null, obsoletedAt: null,
  lines: [{ lineNo: 1, productId: 'pl', sku: 'PL-1', name: 'Plate', uom: 'KG', itemType: 'Raw Material', quantity: 0.5, scrapPercent: 10,
    remarks: null, standardCost: 50, amount: 27.5, subAssemblyBomId: null }],
  operations: [{ sequence: 10, processId: 'cut', processCode: 'CUT', processName: 'Cutting', kind: 'In-house', hourlyRate: 600,
    setupMinutes: 30, cycleMinutes: 5, remarks: null, cost: 350 }],
  cost: { materialCost: 27.5, processCost: 350, total: 377.5, perUnit: 377.5 },
  revisions: [{ id: 'b1', revision: 1, status: 'Draft' }], ...over,
});

function at(route: string, pages: ReturnType<typeof perm>[], routes: Route[], path = '/production/bom/:id', element = <BomPage />) {
  return renderScreen(<Routes><RouterRoute path={path} element={element} /></Routes>, pages, [...LOOKUPS, ...routes], route);
}

describe('BOM cost maths (same as BomService)', () => {
  it('scrap raises the component amount; set-up is per batch, cycle per unit', () => {
    expect(bomLineAmount(0.5, 10, 50)).toBe(27.5);
    expect(bomOperationCost(30, 5, 1, 600)).toBe(350);
    expect(bomOperationCost(30, 5, 4, 600)).toBe(500);
  });
});

describe('Production › Bill of Materials list', () => {
  it('lists revisions with status and cost per unit, and filters on the server', async () => {
    const row: BomSummary = { id: 'b1', productId: 'fg', sku: 'BR-1', productName: 'Bracket', itemType: 'Finished Good', revision: 2,
      status: 'Active', outputQuantity: 1, components: 2, operations: 2, costPerUnit: 535.5, createdAt: '' };
    const { fetch } = renderScreen(<BomsPage />, [perm('bill-of-materials', 'VR')], [
      ['GET', '/api/boms?page=1&pageSize=25', paged([row])],
      ['GET', '/api/boms?page=1&pageSize=25&status=Active', paged([row])],
    ]);
    const table = await screen.findByRole('table', { name: 'Bills of materials' });
    const tr = within(table).getByRole('link', { name: 'BR-1 · Bracket' }).closest('tr')!;
    expect(tr).toHaveTextContent('Active');
    expect(tr).toHaveTextContent('₹535.5');
    expect(screen.queryByRole('link', { name: 'New BOM' })).not.toBeInTheDocument();
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Status filter' }), 'Active');
    await waitFor(() => expect(calls(fetch)).toContain('GET /api/boms?page=1&pageSize=25&status=Active'));
  });
});

describe('Production › Bill of Materials screen', () => {
  it('a new BOM: components and routing with live costs, saved as a draft', async () => {
    const { fetch } = at('/production/bom/new', [perm('bill-of-materials', 'VRWU')], [['POST', '/api/boms', bom()], ['GET', '/api/boms/b1', bom()]]);
    const itemSelect = await screen.findByRole('combobox', { name: 'Item' });
    await waitFor(() => expect(within(itemSelect).getByRole('option', { name: 'BR-1 · Bracket' })).toBeInTheDocument());
    // Only finished / semi-finished items can have a BOM.
    expect(within(itemSelect).queryByRole('option', { name: 'PL-1 · Plate' })).not.toBeInTheDocument();
    await userEvent.selectOptions(itemSelect, 'fg');
    const component = screen.getByRole('combobox', { name: 'Component 1' });
    expect(within(component).queryByRole('option', { name: 'BR-1 · Bracket' })).not.toBeInTheDocument();
    await userEvent.selectOptions(component, 'pl');
    await userEvent.clear(screen.getByRole('spinbutton', { name: 'Quantity 1' }));
    await userEvent.type(screen.getByRole('spinbutton', { name: 'Quantity 1' }), '0.5');
    await userEvent.clear(screen.getByRole('spinbutton', { name: 'Scrap % 1' }));
    await userEvent.type(screen.getByRole('spinbutton', { name: 'Scrap % 1' }), '10');
    expect(screen.getByRole('table', { name: 'Components' })).toHaveTextContent('₹27.50');

    await userEvent.click(screen.getByRole('button', { name: '+ Add step' }));
    expect(screen.getByRole('spinbutton', { name: 'Sequence 1' })).toHaveValue(10);
    const proc = screen.getByRole('combobox', { name: 'Process 1' });
    expect(within(proc).queryByRole('option', { name: /HT/ })).not.toBeInTheDocument();
    await userEvent.selectOptions(proc, 'cut');
    await userEvent.clear(screen.getByRole('spinbutton', { name: 'Set-up minutes 1' }));
    await userEvent.type(screen.getByRole('spinbutton', { name: 'Set-up minutes 1' }), '30');
    await userEvent.clear(screen.getByRole('spinbutton', { name: 'Cycle minutes 1' }));
    await userEvent.type(screen.getByRole('spinbutton', { name: 'Cycle minutes 1' }), '5');
    const cost = screen.getByRole('region', { name: 'Estimated cost' });
    expect(cost).toHaveTextContent('₹350.00');
    expect(cost).toHaveTextContent('₹377.50');

    await userEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(calls(fetch)).toContain('POST /api/boms'));
    expect(body(fetch, 'POST', '/api/boms')).toEqual({
      productId: 'fg', outputQuantity: 1, remarks: null,
      lines: [{ productId: 'pl', quantity: 0.5, scrapPercent: 10, remarks: null }],
      operations: [{ sequence: 10, processId: 'cut', setupMinutes: 30, cycleMinutes: 5, remarks: null }],
    });
  });

  it('a draft is activated; an active one offers a new revision and obsolete, not editing', async () => {
    const active = bom({ status: 'Active', revisions: [{ id: 'b1', revision: 1, status: 'Active' }] });
    const { fetch } = at('/production/bom/b1', [perm('bill-of-materials', 'VRWUD')], [
      ['GET', '/api/boms/b1', bom()],
      ['POST', '/api/boms/b1/activate', active],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Activate' }));
    await waitFor(() => expect(calls(fetch)).toContain('POST /api/boms/b1/activate'));
    expect(await screen.findByRole('status')).toHaveTextContent('Activated');
    expect(screen.getByRole('button', { name: 'New revision' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Make obsolete' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Save draft' })).not.toBeInTheDocument();
    expect(screen.queryByRole('combobox', { name: 'Component 1' })).not.toBeInTheDocument();
    expect(screen.getByRole('table', { name: 'Components' })).toHaveTextContent('PL-1 · Plate');
    expect(screen.getByRole('region', { name: 'Estimated cost' })).toHaveTextContent('₹377.50');
  });

  it('read-only users see the BOM without actions; other revisions are linked', async () => {
    at('/production/bom/b1', [perm('bill-of-materials', 'VR')], [
      ['GET', '/api/boms/b1', bom({ status: 'Obsolete', revision: 1,
        revisions: [{ id: 'b2', revision: 2, status: 'Active' }, { id: 'b1', revision: 1, status: 'Obsolete' }] })],
    ]);
    expect(await screen.findByRole('link', { name: 'Rev. 2' })).toHaveAttribute('href', '/production/bom/b2');
    for (const name of ['Activate', 'New revision', 'Make obsolete', 'Delete draft', 'Save draft'])
      expect(screen.queryByRole('button', { name })).not.toBeInTheDocument();
  });
});

describe('Work order: Fill from BOM', () => {
  it('replaces the materials with the active BOM\'s, scaled to the quantity', async () => {
    const { fetch } = at('/production/work-orders/new', [perm('work-orders', 'VRW')], [
      ['GET', '/api/sales/lookups/open-pos', []],
      ['GET', '/api/boms/requirements?productId=fg&quantity=3', {
        bomId: 'b1', revision: 2, quantity: 3,
        lines: [{ productId: 'pl', sku: 'PL-1', name: 'Plate', exact: 1.98, quantity: 2 }, { productId: 'bo', sku: 'BO-1', name: 'Bolt', exact: 12, quantity: 12 }],
      }],
    ], '/production/work-orders/:id', <WorkOrderPage />);
    const item = await screen.findByRole('combobox', { name: 'Item to produce' });
    await waitFor(() => expect(within(item).getByRole('option', { name: 'BR-1 · Bracket' })).toBeInTheDocument());
    expect(screen.queryByRole('button', { name: 'Fill from BOM' })).not.toBeInTheDocument();
    await userEvent.selectOptions(item, 'fg');
    await userEvent.clear(screen.getByRole('spinbutton', { name: 'Quantity' }));
    await userEvent.type(screen.getByRole('spinbutton', { name: 'Quantity' }), '3');
    await userEvent.click(screen.getByRole('button', { name: 'Fill from BOM' }));
    await waitFor(() => expect(calls(fetch)).toContain('GET /api/boms/requirements?productId=fg&quantity=3'));
    expect(await screen.findByRole('combobox', { name: 'Material 1' })).toHaveValue('pl');
    expect(screen.getByRole('spinbutton', { name: 'Material quantity 1' })).toHaveValue(2);
    expect(screen.getByRole('spinbutton', { name: 'Material quantity 2' })).toHaveValue(12);
  });
});
