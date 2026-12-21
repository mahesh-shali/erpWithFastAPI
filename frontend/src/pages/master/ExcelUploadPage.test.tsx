import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { UploadKind, UploadRequest, UploadResult } from '../../api/client';
import { calls, jsonResponse, perm, renderScreen, type Route } from '../../test/utils';
import { CustomersPage } from '../DataPages';
import { ExcelUploadPage, MAX_UPLOAD_BYTES } from './ExcelUploadPage';

const kind = (k: Partial<UploadKind>): UploadKind => ({
  key: 'items', name: 'Items', route: '/master/items', match: 'SKU', canRead: true, canAdd: true, canUpdate: true,
  columns: [{ header: 'SKU', required: true, note: 'The code.', options: [] }, { header: 'Active', required: false, note: null, options: ['Yes', 'No'] }], ...k,
});
const KINDS = [kind({}), kind({ key: 'customers', name: 'Customers', route: '/master/customers', match: 'Name', canRead: false, canUpdate: false })];
const result = (r: Partial<UploadResult>): UploadResult => ({
  kind: 'items', sheet: 'Items', imported: false, rows: 2, added: 2, changed: 0, same: 0, skipped: 0, errors: 0, warnings: 0,
  problems: [], preview: [{ row: 2, action: 'Add', key: 'A-1', name: 'Shaft', changes: [] }], ignoredColumns: [], ...r,
});
const PAGES = [perm('master-upload', 'VRW')];
const open = (post: unknown, route = '/master/excel-upload', extra: Route[] = []) =>
  renderScreen(<ExcelUploadPage />, PAGES, [['GET', '/api/master-upload', KINDS], ['POST', '/api/master-upload/*', post], ...extra], route);
const xlsx = (name = 'items.xlsx') => new File(['PK-sheet'], name);
const bodies = (f: ReturnType<typeof open>['fetch']) =>
  f.mock.calls.filter(([, i]) => i?.method === 'POST').map(([, i]) => JSON.parse(String(i!.body)) as UploadRequest);

describe('Excel upload', () => {
  beforeEach(() => vi.restoreAllMocks());

  it('checks the chosen file first and saves it only on Import', async () => {
    const { fetch } = open((b: unknown) => result({ imported: (b as UploadRequest).import, ignoredColumns: ['Remark'] }));
    await userEvent.upload(await screen.findByLabelText('Excel file'), xlsx());
    expect(await screen.findByRole('button', { name: 'Import 2 records' })).toBeEnabled();
    expect(screen.getByText(/aren't used: Remark/)).toBeInTheDocument();
    expect(within(screen.getByRole('table', { name: 'Preview' })).getByRole('row', { name: /A-1 Shaft New/ })).toBeInTheDocument();
    expect(bodies(fetch)).toEqual([{ fileName: 'items.xlsx', content: btoa('PK-sheet'), updateExisting: false, import: false }]);

    await userEvent.click(screen.getByRole('button', { name: 'Import 2 records' }));
    expect(await screen.findByText(/Saved: 2 added, 0 changed/)).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Open Items' })).toHaveAttribute('href', '/master/items');
    expect(bodies(fetch)[1].import).toBe(true);
    expect(screen.queryByRole('button', { name: /^Import/ })).not.toBeInTheDocument(); // not twice
  });

  it('shows what is wrong by row and column, without an import button', async () => {
    open(result({ errors: 1, added: 1, warnings: 300, problems: [{ severity: 'Error', row: 7, column: 'Sales price', message: "ten isn't a number." }] }));
    await userEvent.upload(await screen.findByLabelText('Excel file'), xlsx());
    expect(await screen.findByText(/1 error: nothing can be saved yet/)).toBeInTheDocument();
    expect(within(screen.getByRole('table', { name: 'Problems' })).getByRole('row', { name: "7 Sales price Error ten isn't a number." })).toBeInTheDocument();
    expect(screen.getByText('The first 1 of 301.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Import/ })).not.toBeInTheDocument();
  });

  it('checks again when existing records may change', async () => {
    const { fetch } = open((b: unknown) => (b as UploadRequest).updateExisting
      ? result({ added: 0, changed: 1, same: 1, preview: [{ row: 2, action: 'Change', key: 'A-1', name: null, changes: ['Sales price: 100 → 120'] }] })
      : result({ added: 0, skipped: 2, preview: [] }));
    await userEvent.upload(await screen.findByLabelText('Excel file'), xlsx());
    expect(await screen.findByText(/2 already there and left out/)).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: '3. Nothing to import' })).toBeInTheDocument();
    await userEvent.click(screen.getByLabelText('Change records that are already there'));
    expect(await screen.findByText('Sales price: 100 → 120')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Import 1 record' })).toBeInTheDocument();
    expect(bodies(fetch).map((b) => b.updateExisting)).toEqual([false, true]);
  });

  it('refuses other files without sending them, and shows what the API refuses', async () => {
    const { fetch } = open(jsonResponse({ title: 'This workbook has a password' }, 400));
    const input = await screen.findByLabelText('Excel file');
    const user = userEvent.setup({ applyAccept: false });
    await user.upload(input, xlsx('items.csv'));
    expect(await screen.findByRole('alert')).toHaveTextContent('Choose an Excel Workbook');
    const large = xlsx();
    Object.defineProperty(large, 'size', { value: MAX_UPLOAD_BYTES + 1 });
    await user.upload(input, large);
    expect(await screen.findByRole('alert')).toHaveTextContent('larger than 3 MB');
    expect(bodies(fetch)).toHaveLength(0);
    await user.upload(input, xlsx());
    await waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent('has a password'));
  });

  it('opens on the master in the address, downloads its sheet and offers only what the rights allow', async () => {
    const blobs: Blob[] = [];
    Object.assign(URL, { createObjectURL: (b: Blob) => { blobs.push(b); return 'blob:x'; }, revokeObjectURL: () => {} });
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});
    const { fetch } = open(result({}), '/master/excel-upload?kind=customers',
      [['GET', '/api/master-upload/*', { fileName: 'c.xlsx', contentType: 'application/x', content: btoa('ÿA'), base64: true }]]);
    expect(await screen.findByLabelText('Master')).toHaveValue('customers');
    expect(screen.queryByLabelText('Change records that are already there')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Download with current data' })).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Download empty sheet' }));
    await waitFor(() => expect(blobs).toHaveLength(1));
    expect(blobs[0].size).toBe(2); // bytes, not UTF-8 text
    expect(calls(fetch)).toContain('GET /api/master-upload/customers/file');
    await userEvent.selectOptions(screen.getByLabelText('Master'), 'items');
    expect(screen.getByRole('button', { name: 'Download with current data' })).toBeInTheDocument();
  });

  it('is linked from a master only for those who may upload', async () => {
    const routes: Route[] = [['GET', '/api/customers*', { items: [], page: 1, pageSize: 25, total: 0 }]];
    const { unmount } = renderScreen(<CustomersPage />, [...PAGES, perm('customers', 'VRW')], routes);
    expect(await screen.findByRole('link', { name: 'Upload from Excel' })).toHaveAttribute('href', '/master/excel-upload?kind=customers');
    unmount();
    renderScreen(<CustomersPage />, [perm('customers', 'VRW')], routes);
    await screen.findByRole('button', { name: 'Add customer' });
    expect(screen.queryByRole('link', { name: 'Upload from Excel' })).not.toBeInTheDocument();
  });
});
