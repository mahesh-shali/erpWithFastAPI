import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { Material, Process, Product } from '../../api/client';
import { calls, jsonResponse, perm, renderScreen } from '../../test/utils';
import { ProductsPage } from '../DataPages';
import { MaterialsPage, ProcessesPage } from './EngineeringPages';

afterEach(() => vi.restoreAllMocks());

const en8: Material = { id: 'm1', code: 'EN8', name: 'Medium carbon steel', specification: 'IS 1570', density: 7.85, isActive: true, itemCount: 2 };
const ss: Material = { id: 'm2', code: 'SS304', name: 'Stainless steel', specification: null, density: null, isActive: false, itemCount: 0 };
const turn: Process = { id: 'p1', code: 'TURN', name: 'CNC turning', kind: 'In-house', hourlyRate: 650, description: 'Lathe LT-2', isActive: true, bomCount: 0 };
const ht: Process = { id: 'p2', code: 'HT', name: 'Heat treatment', kind: 'Subcontract', hourlyRate: 0, description: null, isActive: true, bomCount: 3 };
const body = (spy: ReturnType<typeof renderScreen>['fetch'], method: string, url: string) =>
  JSON.parse(String(spy.mock.calls.find(([u, i]) => String(u) === url && i?.method === method)![1]!.body));

describe('Master › Materials screen', () => {
  it('lists grades with standard, density and item count; only unused ones can be deleted', async () => {
    renderScreen(<MaterialsPage />, [perm('materials', 'VRWUD')], [['GET', '/api/materials', [en8, ss]]]);
    const table = await screen.findByRole('table', { name: 'Materials' });
    const row = within(table).getByText('EN8').closest('tr')!;
    expect(row).toHaveTextContent('IS 1570');
    expect(row).toHaveTextContent('7.85');
    expect(within(row).queryByRole('button', { name: 'Delete' })).not.toBeInTheDocument();
    const other = within(table).getByText('SS304').closest('tr')!;
    expect(other).toHaveTextContent('Inactive');
    expect(within(other).getByRole('button', { name: 'Delete' })).toBeInTheDocument();
  });

  it('adds a material with the grade upper-cased; a blank density is sent as null', async () => {
    const { fetch } = renderScreen(<MaterialsPage />, [perm('materials', 'VRW')], [
      ['GET', '/api/materials', []],
      ['POST', '/api/materials', { ...ss, id: 'm3', code: 'EN19' }],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Add material' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Grade' }), 'en19');
    await userEvent.type(screen.getByRole('textbox', { name: 'Name' }), 'Alloy steel');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(calls(fetch)).toContain('POST /api/materials'));
    expect(body(fetch, 'POST', '/api/materials')).toEqual({ code: 'EN19', name: 'Alloy steel', specification: null, density: null, isActive: true });
  });

  it('read-only users see the list only', async () => {
    renderScreen(<MaterialsPage />, [perm('materials', 'VR')], [['GET', '/api/materials', [en8, ss]]]);
    await screen.findByRole('table', { name: 'Materials' });
    expect(screen.queryByRole('button', { name: 'Add material' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Edit' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Delete' })).not.toBeInTheDocument();
  });
});

describe('Master › Processes screen', () => {
  it('lists processes with kind and rate; one used on BOMs has no Delete', async () => {
    renderScreen(<ProcessesPage />, [perm('processes', 'VRWUD')], [['GET', '/api/processes', [ht, turn]]]);
    const table = await screen.findByRole('table', { name: 'Processes' });
    const row = within(table).getByText('TURN').closest('tr')!;
    expect(row).toHaveTextContent('In-house');
    expect(row).toHaveTextContent('₹650');
    expect(within(row).getByRole('button', { name: 'Delete' })).toBeInTheDocument();
    expect(within(within(table).getByText('HT').closest('tr')!).queryByRole('button', { name: 'Delete' })).not.toBeInTheDocument();
  });

  it('edits a process: kind and rate', async () => {
    const { fetch } = renderScreen(<ProcessesPage />, [perm('processes', 'VRWU')], [
      ['GET', '/api/processes', [turn]],
      ['PUT', '/api/processes/p1', { ...turn, kind: 'Subcontract', hourlyRate: 700 }],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Edit' }));
    const form = screen.getByRole('form', { name: 'Edit process' });
    await userEvent.selectOptions(within(form).getByRole('combobox', { name: 'Done' }), 'Subcontract');
    await userEvent.clear(within(form).getByRole('spinbutton', { name: 'Rate / hour (₹)' }));
    await userEvent.type(within(form).getByRole('spinbutton', { name: 'Rate / hour (₹)' }), '700');
    await userEvent.click(within(form).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(calls(fetch)).toContain('PUT /api/processes/p1'));
    expect(body(fetch, 'PUT', '/api/processes/p1')).toEqual({
      code: 'TURN', name: 'CNC turning', kind: 'Subcontract', hourlyRate: 700, description: 'Lathe LT-2', isActive: true,
    });
  });

  it('shows the server error', async () => {
    const { fetch } = renderScreen(<ProcessesPage />, [perm('processes', 'VRW')], [
      ['GET', '/api/processes', [turn]],
      ['POST', '/api/processes', jsonResponse({ detail: 'Process TURN already exists.' }, 409)],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Add process' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Code' }), 'turn');
    await userEvent.type(screen.getByRole('textbox', { name: 'Name' }), 'Again');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Process TURN already exists.');
    expect(calls(fetch)).toContain('POST /api/processes');
  });
});

describe('Items form: material', () => {
  it('picks an active material; an item keeps its inactive one', async () => {
    const shaft: Product = { id: 'i1', sku: 'SH-1', name: 'Shaft', category: null, unitPrice: 10, stockQuantity: 0, materialId: 'm2', material: 'SS304' };
    const { fetch } = renderScreen(<ProductsPage />, [perm('products', 'VRWU')], [
      ['GET', '/api/products*', { items: [shaft], page: 1, pageSize: 25, total: 1 }],
      ['GET', '/api/materials?activeOnly=true', [en8]],
      ['PUT', '/api/products/i1', (b: unknown) => ({ ...shaft, ...(b as object) })],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Edit' }));
    const form = screen.getByRole('form', { name: 'Edit item' });
    const material = within(form).getByRole('combobox', { name: 'Material' });
    await waitFor(() => expect(within(material).getByRole('option', { name: 'EN8 · Medium carbon steel' })).toBeInTheDocument());
    expect(material).toHaveValue('m2');
    expect(within(material).getByRole('option', { name: 'SS304 · inactive' })).toBeInTheDocument();
    await userEvent.selectOptions(material, 'm1');
    await userEvent.click(within(form).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(calls(fetch)).toContain('PUT /api/products/i1'));
    expect(body(fetch, 'PUT', '/api/products/i1')).toMatchObject({ materialId: 'm1' });
  });
});
