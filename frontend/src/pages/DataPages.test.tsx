import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { calls, jsonResponse, perm, renderScreen } from '../test/utils';
import { AssistantPage, CustomersPage, OrdersPage, ProductsPage, VendorsPage } from './DataPages';

const customers = [
  { id: 'c1', name: 'Acme Traders', email: 'acme@x.com', city: 'Pune', country: 'India' },
  { id: 'c2', name: 'No Contact Ltd', email: null, city: null, country: null },
];
const products = [
  { id: 'p1', sku: 'SKU-1', name: 'Widget', category: 'Tools', unitPrice: 1234.5, stockQuantity: 7 },
  { id: 'p2', sku: 'SKU-2', name: 'Gadget', category: null, unitPrice: 99, stockQuantity: 0 },
];
const paged = <T,>(items: T[]) => ({ items, page: 1, pageSize: 25, total: items.length });

describe('Customers screen', () => {
  it('lists customers with a dash for missing fields', async () => {
    renderScreen(<CustomersPage />, [perm('customers', 'VR')], [['GET', '/api/customers*', paged(customers)]]);

    const table = await screen.findByRole('table', { name: 'Customers' });
    expect(await within(table).findByText('Acme Traders')).toBeInTheDocument();
    const row = within(table).getByText('No Contact Ltd').closest('tr')!;
    expect(within(row).getAllByText('—')).toHaveLength(7); // contact, email, phone, city, state, GSTIN, country
    expect(screen.getByText('Showing 1–2 of 2 customers.')).toBeInTheDocument();
  });

  it('hides Delete without the delete right', async () => {
    renderScreen(<CustomersPage />, [perm('customers', 'VRWU')], [['GET', '/api/customers*', paged(customers)]]);
    await screen.findByText('Acme Traders');
    expect(screen.queryByRole('button', { name: 'Delete' })).not.toBeInTheDocument();
  });

  it('deletes after confirmation and reloads the list', async () => {
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    let list = customers;
    const { fetch } = renderScreen(<CustomersPage />, [perm('customers', 'VRWUD')], [
      ['GET', '/api/customers*', () => paged(list)],
      ['DELETE', '/api/customers/c1', () => { list = customers.slice(1); return undefined; }],
    ]);

    await userEvent.click((await screen.findAllByRole('button', { name: 'Delete' }))[0]);

    await waitFor(() => expect(screen.queryByText('Acme Traders')).not.toBeInTheDocument());
    expect(calls(fetch)).toContain('DELETE /api/customers/c1');
  });

  it('does nothing when the confirmation is cancelled', async () => {
    vi.spyOn(window, 'confirm').mockReturnValue(false);
    const { fetch } = renderScreen(<CustomersPage />, [perm('customers', 'VRWUD')],
      [['GET', '/api/customers*', paged(customers)]]);
    await userEvent.click((await screen.findAllByRole('button', { name: 'Delete' }))[0]);
    expect(calls(fetch).some((c) => c.startsWith('DELETE'))).toBe(false);
  });

  it('shows the server error when delete is refused', async () => {
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    renderScreen(<CustomersPage />, [perm('customers', 'VRWUD')], [
      ['GET', '/api/customers*', paged(customers)],
      ['DELETE', '/api/customers/c1', jsonResponse({ title: 'Customer has orders' }, 409)],
    ]);
    await userEvent.click((await screen.findAllByRole('button', { name: 'Delete' }))[0]);
    expect(await screen.findByRole('alert')).toHaveTextContent('Customer has orders');
  });

  it('shows the load error', async () => {
    renderScreen(<CustomersPage />, [perm('customers', 'VR')],
      [['GET', '/api/customers*', jsonResponse({ title: 'Forbidden' }, 403)]]);
    expect(await screen.findByRole('alert')).toHaveTextContent('Forbidden');
  });
});

describe('Products screen', () => {
  it('lists products with price in rupees and stock', async () => {
    renderScreen(<ProductsPage />, [perm('products', 'VR')], [['GET', '/api/products*', paged(products)]]);
    const row = (await screen.findByText('Widget')).closest('tr')!;
    expect(row).toHaveTextContent('SKU-1');
    expect(row).toHaveTextContent('Tools');
    expect(row).toHaveTextContent('₹1,234.50');
    expect(row).toHaveTextContent('7');
    expect(screen.getByText('Gadget').closest('tr')).toHaveTextContent('—');
    expect(screen.queryByRole('button', { name: 'Delete' })).not.toBeInTheDocument();
  });

  it('deletes a product with the delete right', async () => {
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    let list = products;
    const { fetch } = renderScreen(<ProductsPage />, [perm('products', 'VRWUD')], [
      ['GET', '/api/products*', () => paged(list)],
      ['DELETE', '/api/products/p2', () => { list = products.slice(0, 1); return undefined; }],
    ]);
    await screen.findByText('Gadget');
    await userEvent.click(screen.getAllByRole('button', { name: 'Delete' })[1]);
    await waitFor(() => expect(screen.queryByText('Gadget')).not.toBeInTheDocument());
    expect(calls(fetch)).toContain('DELETE /api/products/p2');
  });
});

describe('Orders screen', () => {
  it('lists the latest orders with status, item count and total', async () => {
    renderScreen(<OrdersPage />, [perm('orders', 'VR')], [['GET', '/api/orders?limit=25', [
      { id: 'o1', customerId: 'c1', status: 'Paid', totalAmount: 2500, orderedAt: '2026-11-10T10:00:00Z', items: [{}, {}] },
    ]]]);
    const row = (await screen.findByText('Paid')).closest('tr')!;
    expect(row).toHaveTextContent('₹2,500.00');
    expect(within(row).getAllByRole('cell')[2]).toHaveTextContent('2');
    expect(screen.getByText('Latest 25 orders.')).toBeInTheDocument();
  });

  it('shows the load error', async () => {
    renderScreen(<OrdersPage />, [perm('orders', 'VR')],
      [['GET', '/api/orders?limit=25', jsonResponse({ title: 'Server error' }, 500)]]);
    expect(await screen.findByRole('alert')).toHaveTextContent('Server error');
  });
});

describe('AI Assistant screen', () => {
  it('renders the chat panel', async () => {
    renderScreen(<AssistantPage />, [perm('ai-chat', 'VR')]);
    expect(screen.getByRole('heading', { name: 'AI Assistant' })).toBeInTheDocument();
    expect(screen.getByLabelText('question')).toBeInTheDocument();
  });
});

describe('Customers and Items: search and pages', () => {
  it('searches customers on the server and pages through them', async () => {
    const many = Array.from({ length: 25 }, (_, i) => ({ id: `c${i}`, name: `Customer ${i}`, email: null, city: null, country: null }));
    const { fetch } = renderScreen(<CustomersPage />, [perm('customers', 'VR')], [
      ['GET', '/api/customers?page=1&pageSize=25', { items: many, page: 1, pageSize: 25, total: 30 }],
      ['GET', '/api/customers?page=2&pageSize=25', { items: [customers[0]], page: 2, pageSize: 25, total: 30 }],
      ['GET', '/api/customers?page=1&pageSize=25&search=Acme', paged([customers[0]])],
    ]);
    expect(await screen.findByText('Showing 1–25 of 30 customers.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Next ›' }));
    expect(await screen.findByText('Showing 26–30 of 30 customers.')).toBeInTheDocument();
    await userEvent.type(screen.getByRole('searchbox'), 'Acme');
    await waitFor(() => expect(calls(fetch)).toContain('GET /api/customers?page=1&pageSize=25&search=Acme'));
    expect(await screen.findByText('Showing 1–1 of 1 customers.')).toBeInTheDocument();
  });

  it('a new customer is searched for after saving, so it shows even beyond the first page', async () => {
    const { fetch } = renderScreen(<CustomersPage />, [perm('customers', 'VRW')], [
      ['GET', '/api/customers?page=1&pageSize=25', { items: [], page: 1, pageSize: 25, total: 300 }],
      ['GET', '/api/customers?page=1&pageSize=25&search=Zeta+Pumps', paged([{ id: 'z', name: 'Zeta Pumps', email: null, city: null, country: null }])],
      ['POST', '/api/customers', (b: unknown) => ({ id: 'z', ...(b as object) })],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Add customer' }));
    await userEvent.type(within(screen.getByRole('form', { name: 'Add customer' })).getByLabelText('Name'), 'Zeta Pumps');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByRole('cell', { name: 'Zeta Pumps' })).toBeInTheDocument();
    expect(screen.getByRole('searchbox')).toHaveValue('Zeta Pumps');
    expect(calls(fetch)).toContain('GET /api/customers?page=1&pageSize=25&search=Zeta+Pumps');
  });

  it('items page through the server list', async () => {
    const { fetch } = renderScreen(<ProductsPage />, [perm('products', 'VR')], [
      ['GET', '/api/products?page=1&pageSize=25', { items: products, page: 1, pageSize: 25, total: 40 }],
      ['GET', '/api/products?page=2&pageSize=25', { items: products, page: 2, pageSize: 25, total: 40 }],
    ]);
    expect(await screen.findByText('Showing 1–25 of 40 items.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Next ›' }));
    await waitFor(() => expect(calls(fetch)).toContain('GET /api/products?page=2&pageSize=25'));
  });
});

const vendor = (id: string, name: string, extra: object = {}) => ({
  id, name, contactPerson: null, email: null, phone: null, taxId: null, pan: null, address: null, city: null, state: null,
  postalCode: null, country: null, paymentTermsDays: 0, bankName: null, bankAccountNo: null, bankIfsc: null, notes: null, ...extra,
});
const vendors = [
  vendor('v1', 'Steel Mart', { contactPerson: 'Ravi', email: 'sales@steelmart.in', phone: '98200 00000', city: 'Pune',
    state: 'Maharashtra', taxId: '27AAAAA0000A1Z5', paymentTermsDays: 30 }),
  vendor('v2', 'Bare Supplier'),
];

describe('Vendors screen', () => {
  it('lists vendors with payment terms and a dash for missing fields', async () => {
    renderScreen(<VendorsPage />, [perm('vendors', 'VR')], [['GET', '/api/vendors*', paged(vendors)]]);

    const table = await screen.findByRole('table', { name: 'Vendors' });
    const full = (await within(table).findByText('Steel Mart')).closest('tr')!;
    expect(within(full).getByText('30 days')).toBeInTheDocument();
    const bare = within(table).getByText('Bare Supplier').closest('tr')!;
    expect(within(bare).getAllByText('—')).toHaveLength(6); // contact, email, phone, city, state, GSTIN
    expect(within(bare).getByText('Immediate')).toBeInTheDocument();
    expect(screen.getByText('Showing 1–2 of 2 vendors.')).toBeInTheDocument();
  });

  it('read-only users get no Add, Edit or Delete buttons', async () => {
    renderScreen(<VendorsPage />, [perm('vendors', 'VR')], [['GET', '/api/vendors*', paged(vendors)]]);
    await screen.findByText('Steel Mart');
    for (const name of ['Add vendor', 'Edit', 'Delete']) expect(screen.queryByRole('button', { name })).not.toBeInTheDocument();
  });

  it('adds a vendor with tax and bank details, then searches for it', async () => {
    let posted: Record<string, unknown> | null = null;
    const { fetch } = renderScreen(<VendorsPage />, [perm('vendors', 'VRW')], [
      ['GET', '/api/vendors?page=1&pageSize=25', paged([])],
      ['GET', '/api/vendors?page=1&pageSize=25&search=Zeta+Castings', paged([vendor('z', 'Zeta Castings')])],
      ['POST', '/api/vendors', (b: unknown) => { posted = b as Record<string, unknown>; return { id: 'z', ...posted }; }],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Add vendor' }));
    const form = screen.getByRole('form', { name: 'Add vendor' });
    await userEvent.type(within(form).getByLabelText('Name'), 'Zeta Castings');
    await userEvent.type(within(form).getByLabelText('PAN'), 'ABCDE1234F');
    await userEvent.type(within(form).getByLabelText('Bank name'), 'HDFC Bank');
    await userEvent.type(within(form).getByLabelText('Account number'), '50100123456789');
    await userEvent.type(within(form).getByLabelText('IFSC'), 'HDFC0001234');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));

    expect(await screen.findByRole('cell', { name: 'Zeta Castings' })).toBeInTheDocument();
    expect(posted).toMatchObject({
      name: 'Zeta Castings', pan: 'ABCDE1234F', bankName: 'HDFC Bank', bankAccountNo: '50100123456789', bankIfsc: 'HDFC0001234',
      paymentTermsDays: 30, country: 'India', email: null, notes: null,
    });
    expect(calls(fetch)).toContain('GET /api/vendors?page=1&pageSize=25&search=Zeta+Castings');
  });

  it('edits a vendor with PUT and keeps the other fields', async () => {
    let put: Record<string, unknown> | null = null;
    renderScreen(<VendorsPage />, [perm('vendors', 'VRWU')], [
      ['GET', '/api/vendors*', paged(vendors)],
      ['PUT', '/api/vendors/v1', (b: unknown) => { put = b as Record<string, unknown>; return { id: 'v1', ...put }; }],
    ]);
    await userEvent.click((await screen.findAllByRole('button', { name: 'Edit' }))[0]);
    const form = screen.getByRole('form', { name: 'Edit vendor' });
    const phone = within(form).getByLabelText('Phone');
    await userEvent.clear(phone);
    await userEvent.type(phone, '020 1234 5678');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));

    await waitFor(() => expect(screen.queryByRole('form', { name: 'Edit vendor' })).not.toBeInTheDocument());
    expect(put).toMatchObject({ name: 'Steel Mart', phone: '020 1234 5678', taxId: '27AAAAA0000A1Z5', paymentTermsDays: 30 });
  });

  it('shows the server validation error and keeps the form open', async () => {
    renderScreen(<VendorsPage />, [perm('vendors', 'VRW')], [
      ['GET', '/api/vendors*', paged([])],
      ['POST', '/api/vendors', jsonResponse({ title: 'One or more validation errors occurred.' }, 400)],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Add vendor' }));
    await userEvent.type(within(screen.getByRole('form', { name: 'Add vendor' })).getByLabelText('Name'), 'X');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('validation errors');
    expect(screen.getByRole('form', { name: 'Add vendor' })).toBeInTheDocument();
  });

  it('deletes after confirmation and reloads the list', async () => {
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    let list = vendors;
    const { fetch } = renderScreen(<VendorsPage />, [perm('vendors', 'VRWUD')], [
      ['GET', '/api/vendors*', () => paged(list)],
      ['DELETE', '/api/vendors/v1', () => { list = vendors.slice(1); return undefined; }],
    ]);
    await userEvent.click((await screen.findAllByRole('button', { name: 'Delete' }))[0]);
    await waitFor(() => expect(screen.queryByText('Steel Mart')).not.toBeInTheDocument());
    expect(calls(fetch)).toContain('DELETE /api/vendors/v1');
  });

  it('searches on the server', async () => {
    const { fetch } = renderScreen(<VendorsPage />, [perm('vendors', 'VR')], [
      ['GET', '/api/vendors?page=1&pageSize=25', paged(vendors)],
      ['GET', '/api/vendors?page=1&pageSize=25&search=Pune', paged([vendors[0]])],
    ]);
    await screen.findByText('Bare Supplier');
    await userEvent.type(screen.getByRole('searchbox'), 'Pune');
    await waitFor(() => expect(calls(fetch)).toContain('GET /api/vendors?page=1&pageSize=25&search=Pune'));
    await waitFor(() => expect(screen.queryByText('Bare Supplier')).not.toBeInTheDocument());
  });

  it('shows the load error', async () => {
    renderScreen(<VendorsPage />, [perm('vendors', 'VR')], [['GET', '/api/vendors*', jsonResponse({ title: 'Forbidden' }, 403)]]);
    expect(await screen.findByRole('alert')).toHaveTextContent('Forbidden');
  });
});
