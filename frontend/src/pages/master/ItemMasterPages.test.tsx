import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { HsnCode, ItemCategory } from '../../api/client';
import { calls, jsonResponse, perm, renderScreen } from '../../test/utils';
import { ProductsPage } from '../DataPages';
import { CategoriesPage, HsnCodesPage } from './ItemMasterPages';

afterEach(() => vi.restoreAllMocks());

const castings: ItemCategory = { id: 'c1', name: 'Castings', description: 'Grey iron', isActive: true, itemCount: 3 };
const spares: ItemCategory = { id: 'c2', name: 'Spares', description: null, isActive: false, itemCount: 0 };
const bolts: HsnCode = { id: 'h1', code: '7318', kind: 'HSN', description: 'Screws, bolts', taxRate: 18, isActive: true, itemCount: 2 };
const jobWork: HsnCode = { id: 'h2', code: '998898', kind: 'SAC', description: null, taxRate: 18, isActive: true, itemCount: 0 };
const body = (spy: ReturnType<typeof renderScreen>['fetch'], method: string, url: string) =>
  JSON.parse(String(spy.mock.calls.find(([u, i]) => String(u) === url && i?.method === method)![1]!.body));

describe('Master › Categories screen', () => {
  it('lists categories with their item count; only unused ones can be deleted', async () => {
    renderScreen(<CategoriesPage />, [perm('categories', 'VRWUD')], [['GET', '/api/item-categories', [castings, spares]]]);
    const table = await screen.findByRole('table', { name: 'Categories' });
    const row = within(table).getByText('Castings').closest('tr')!;
    expect(row).toHaveTextContent('Grey iron');
    expect(row).toHaveTextContent('3');
    expect(within(row).queryByRole('button', { name: 'Delete' })).not.toBeInTheDocument();
    const spare = within(table).getByText('Spares').closest('tr')!;
    expect(spare).toHaveTextContent('Inactive');
    expect(within(spare).getByRole('button', { name: 'Delete' })).toBeInTheDocument();
  });

  it('adds a category, then renames one and says its items follow', async () => {
    const { fetch } = renderScreen(<CategoriesPage />, [perm('categories', 'VRWUD')], [
      ['GET', '/api/item-categories', [castings]],
      ['POST', '/api/item-categories', { ...spares, id: 'c3', name: 'Fasteners', isActive: true }],
      ['PUT', '/api/item-categories/c1', { ...castings, name: 'Grey castings' }],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Add category' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Name' }), ' Fasteners ');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(calls(fetch)).toContain('POST /api/item-categories'));
    expect(body(fetch, 'POST', '/api/item-categories')).toEqual({ name: 'Fasteners', description: null, isActive: true });

    await userEvent.click(await screen.findByRole('button', { name: 'Edit' }));
    const form = screen.getByRole('form', { name: 'Edit category' });
    await userEvent.clear(within(form).getByRole('textbox', { name: 'Name' }));
    await userEvent.type(within(form).getByRole('textbox', { name: 'Name' }), 'Grey castings');
    expect(form).toHaveTextContent('The new name is written to its 3 item(s).');
    await userEvent.click(within(form).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(calls(fetch)).toContain('PUT /api/item-categories/c1'));
    expect(body(fetch, 'PUT', '/api/item-categories/c1')).toEqual({ name: 'Grey castings', description: 'Grey iron', isActive: true });
  });

  it('shows the server error when a delete is refused; read-only users get no buttons', async () => {
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    renderScreen(<CategoriesPage />, [perm('categories', 'VRWUD')], [
      ['GET', '/api/item-categories', [spares]],
      ['DELETE', '/api/item-categories/c2', jsonResponse({ detail: 'Spares is in use.' }, 409)],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Delete' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Spares is in use.');
  });

  it('read-only users see the list only', async () => {
    renderScreen(<CategoriesPage />, [perm('categories', 'VR')], [['GET', '/api/item-categories', [castings, spares]]]);
    await screen.findByRole('table', { name: 'Categories' });
    expect(screen.queryByRole('button', { name: 'Add category' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Edit' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Delete' })).not.toBeInTheDocument();
  });
});

describe('Master › HSN / SAC codes screen', () => {
  it('lists and searches codes on the server', async () => {
    const { fetch } = renderScreen(<HsnCodesPage />, [perm('hsn-codes', 'VR')], [
      ['GET', '/api/hsn-codes', [bolts, jobWork]],
      ['GET', '/api/hsn-codes?search=9988', [jobWork]],
    ]);
    const table = await screen.findByRole('table', { name: 'HSN / SAC codes' });
    expect(within(table).getByText('7318').closest('tr')).toHaveTextContent('Screws, bolts');
    expect(within(table).getByText('998898').closest('tr')).toHaveTextContent('SAC');
    expect(screen.queryByRole('button', { name: 'Add code' })).not.toBeInTheDocument();
    await userEvent.type(screen.getByRole('searchbox', { name: 'Search' }), '9988');
    await waitFor(() => expect(calls(fetch)).toContain('GET /api/hsn-codes?search=9988'));
    await waitFor(() => expect(screen.queryByText('7318')).not.toBeInTheDocument());
  });

  it('adds a code with the kind taken from the code', async () => {
    const { fetch } = renderScreen(<HsnCodesPage />, [perm('hsn-codes', 'VRW')], [
      ['GET', '/api/hsn-codes', []],
      ['POST', '/api/hsn-codes', { ...bolts, id: 'h3', code: '8481', itemCount: 0 }],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Add code' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Code' }), '8481');
    await userEvent.type(screen.getByRole('textbox', { name: 'Description' }), 'Taps and valves');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(calls(fetch)).toContain('POST /api/hsn-codes'));
    expect(body(fetch, 'POST', '/api/hsn-codes')).toEqual({
      code: '8481', kind: null, description: 'Taps and valves', taxRate: 18, isActive: true, applyToItems: false,
    });
  });

  it('a new GST rate can be applied to the code\'s items', async () => {
    const { fetch } = renderScreen(<HsnCodesPage />, [perm('hsn-codes', 'VRWU')], [
      ['GET', '/api/hsn-codes', [bolts]],
      ['PUT', '/api/hsn-codes/h1', { ...bolts, taxRate: 12 }],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Edit' }));
    const form = screen.getByRole('form', { name: 'Edit code' });
    expect(within(form).queryByRole('checkbox', { name: /Apply the new GST/ })).not.toBeInTheDocument();
    await userEvent.clear(within(form).getByRole('spinbutton', { name: 'GST %' }));
    await userEvent.type(within(form).getByRole('spinbutton', { name: 'GST %' }), '12');
    await userEvent.click(within(form).getByRole('checkbox', { name: 'Apply the new GST % to its 2 item(s)' }));
    await userEvent.click(within(form).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(calls(fetch)).toContain('PUT /api/hsn-codes/h1'));
    expect(body(fetch, 'PUT', '/api/hsn-codes/h1')).toMatchObject({ code: '7318', taxRate: 12, applyToItems: true });
  });
});

describe('Items form uses the masters', () => {
  it('suggests categories and codes, and a known code fills its GST %', async () => {
    const { fetch } = renderScreen(<ProductsPage />, [perm('products', 'VRW')], [
      ['GET', '/api/products*', { items: [], page: 1, pageSize: 25, total: 0 }],
      ['GET', '/api/item-categories?activeOnly=true', [castings]],
      ['GET', '/api/hsn-codes?activeOnly=true', [{ ...bolts, taxRate: 12 }]],
      ['POST', '/api/products', (b: unknown) => ({ id: 'n1', stockQuantity: 0, ...(b as object) })],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Add item' }));
    const form = screen.getByRole('form', { name: 'Add item' });
    await waitFor(() => expect(form.querySelector('#item-category-list option[value="Castings"]')).not.toBeNull());
    expect(form.querySelector('#hsn-code-list option[value="7318"]')).not.toBeNull();
    await userEvent.type(within(form).getByLabelText('SKU'), 'B-1');
    await userEvent.type(within(form).getByLabelText('Name'), 'Hex bolt');
    await userEvent.type(within(form).getByLabelText('Price'), '5');
    await userEvent.type(within(form).getByRole('combobox', { name: 'Category' }), 'Castings');
    await userEvent.type(within(form).getByRole('combobox', { name: 'HSN / SAC code' }), '7318');
    expect(within(form).getByRole('spinbutton', { name: 'GST %' })).toHaveValue(12);
    await userEvent.click(within(form).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(calls(fetch)).toContain('POST /api/products'));
    expect(body(fetch, 'POST', '/api/products')).toMatchObject({ category: 'Castings', hsnCode: '7318', taxRate: 12 });
  });
});
