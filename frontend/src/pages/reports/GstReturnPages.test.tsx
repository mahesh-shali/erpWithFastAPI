import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { Gstr1, TallyPreview } from '../../api/client';
import { PermissionsProvider } from '../../auth/PermissionsContext';
import { calls, demoUser, jsonResponse, mockApi, perm, renderScreen, renderWithProviders, signIn } from '../../test/utils';
import { Gstr1Page, TallyUploadPage } from './GstReturnPages';

const tax = { taxable: 1000, igst: 0, cgst: 90, sgst: 90 };
const invoice = { kind: 'Sales Invoice', date: '2026-11-01', placeOfSupply: 'Maharashtra', ...tax, value: 1180 };
const gstr1 = (over: Partial<Gstr1> = {}): Gstr1 => ({
  month: '2026-11', gstin: '27AAACD0000A1ZV', company: 'Maker Ltd', canDownload: true, problems: [],
  sections: [{ key: 'b2b', table: '4A', name: 'Registered customers (B2B)', documents: 1, ...tax }, { key: 'b2cs', table: '7', name: 'Others', documents: 1, ...tax }],
  total: { key: 'total', table: '', name: 'Net of credit notes', documents: 2, ...tax, taxable: 2000 },
  documents: [
    { ...invoice, section: 'b2b', id: 'i1', number: 'SI-00001', party: 'Acme', gstin: '27AAACP1111B1ZB', route: '/sales/invoices/i1' },
    { ...invoice, section: 'b2cs', id: 'i2', number: 'SI-00002', party: 'Walk-in', gstin: null, route: '/sales/invoices/i2' },
  ],
  hsn: [{ registered: true, hsn: '848180', unit: 'NOS', quantity: 2, taxRate: 18, ...tax }],
  series: [{ kind: 'Sales Invoice', from: 'SI-00001', to: 'SI-00003', total: 3, cancelled: 1 }], ...over,
});
const tally = (over: Partial<TallyPreview> = {}): TallyPreview => ({
  from: '2026-11-01', to: '2026-11-30', canDownload: true, problems: [], types: [{ type: 'Sales', count: 1, total: 1180 }],
  ledgers: [{ name: 'Acme', group: 'Sundry Debtors' }],
  vouchers: [{ type: 'Sales', id: 'i1', number: 'SI-00001', date: '2026-11-01', party: 'Acme', total: 1180, route: '/sales/invoices/i1' }], ...over,
});
const G = [perm('gstr1', 'VR')];
const T = [perm('tally-upload', 'VR')];
const refused = () => jsonResponse({ title: 'Not part of your plan.' }, 402);

let saved: { name: string; size: number }[];
beforeEach(() => {
  saved = [];
  let size = 0;
  URL.createObjectURL = vi.fn((b: Blob) => { size = b.size; return 'blob:x'; }) as typeof URL.createObjectURL;
  URL.revokeObjectURL = vi.fn();
  vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) { saved.push({ name: this.download, size }); });
});
afterEach(() => { vi.restoreAllMocks(); localStorage.clear(); });

describe('GSTR-1', () => {
  it('opens on last month and shows the tables', async () => {
    const { fetch } = renderScreen(<Gstr1Page />, G, [['GET', '/api/gstr1?*', gstr1()]]);
    expect(within(await screen.findByRole('table', { name: 'GSTR-1 summary' })).getByText('Registered customers (B2B)')).toBeInTheDocument();
    const d = new Date();
    const last = new Date(d.getFullYear(), d.getMonth() - 1, 1);
    expect(calls(fetch)).toContain(`GET /api/gstr1?month=${last.getFullYear()}-${String(last.getMonth() + 1).padStart(2, '0')}`);
    expect(screen.getByRole('table', { name: 'HSN summary' })).toHaveTextContent('848180');
    expect(screen.getByRole('table', { name: 'Documents issued' })).toHaveTextContent('SI-00003');
    const docs = screen.getByRole('table', { name: 'Documents' });
    expect(within(docs).getByRole('link', { name: 'SI-00002' })).toHaveAttribute('href', '/sales/invoices/i2');
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Table' }), 'b2b');
    expect(within(docs).queryByText('SI-00002')).toBeNull();
  });

  it('downloads the file under its own name', async () => {
    renderScreen(<Gstr1Page />, G, [['GET', '/api/gstr1?*', gstr1()],
      ['GET', '/api/gstr1/file*', { fileName: 'GSTR1_X.json', contentType: 'application/json', content: '{"gstin":"X"}' }]]);
    await waitFor(() => expect(screen.getByRole('button', { name: 'Download JSON' })).toBeEnabled());
    await userEvent.click(screen.getByRole('button', { name: 'Download JSON' }));
    expect(await screen.findByRole('status')).toHaveTextContent('GSTR1_X.json downloaded');
    expect(saved).toEqual([{ name: 'GSTR1_X.json', size: 13 }]);
  });

  it('lists mistakes first, with a link to the document, and keeps the file back', async () => {
    renderScreen(<Gstr1Page />, G, [['GET', '/api/gstr1?*', gstr1({ canDownload: false, problems: [
      { severity: 'Warning', message: "This month isn't over yet", document: null, route: null },
      { severity: 'Error', message: 'Valve has no valid HSN / SAC code', document: 'SI-00001', route: '/sales/invoices/i1' }] })]]);
    const checks = await screen.findByRole('region', { name: 'Checks' });
    expect(checks).toHaveTextContent('1 to correct before the file can be made');
    expect(within(checks).getByRole('link', { name: 'SI-00001' })).toHaveAttribute('href', '/sales/invoices/i1');
    expect(within(checks).getAllByRole('listitem')[0]).toHaveTextContent('HSN');
    expect(screen.getByRole('button', { name: 'Download JSON' })).toBeDisabled();
  });

  it('says what to do with a month without sales', async () => {
    renderScreen(<Gstr1Page />, G, [['GET', '/api/gstr1?*', gstr1({ sections: [], documents: [], hsn: [], series: [], canDownload: false })]]);
    expect(await screen.findByText(/nil return/)).toBeInTheDocument();
  });

  it('leads an administrator without the plan to the plans', async () => {
    renderScreen(<Gstr1Page />, G, [['GET', '/api/gstr1?*', refused()]]);
    expect(await screen.findByRole('link', { name: 'See the plans' })).toHaveAttribute('href', '/settings/billing');
    expect(screen.queryByRole('button', { name: 'Download JSON' })).toBeNull();
  });

  it('tells everyone else to ask their administrator', async () => {
    mockApi([['GET', '/api/me/permissions', { role: 'Manager', pages: G }], ['GET', '/api/gstr1?*', refused()]]);
    signIn({ ...demoUser, role: 'Manager' });
    renderWithProviders(<PermissionsProvider><Gstr1Page /></PermissionsProvider>);
    expect(await screen.findByText(/Ask your administrator/)).toBeInTheDocument();
  });
});

describe('Tally upload', () => {
  it('shows what goes to Tally and downloads both files', async () => {
    const { fetch } = renderScreen(<TallyUploadPage />, T, [['GET', '/api/tally?*', tally()],
      ['GET', '/api/tally/file*', (_: unknown, url: string) => ({ fileName: url.includes('masters') ? 'm.xml' : 'v.xml', contentType: 'application/xml', content: '<X/>' })]]);
    expect(await screen.findByRole('table', { name: 'Ledgers' })).toHaveTextContent('Sundry Debtors');
    expect(screen.getByRole('link', { name: 'SI-00001' })).toHaveAttribute('href', '/sales/invoices/i1');
    await userEvent.click(screen.getByRole('button', { name: '1. Download ledgers' }));
    expect(await screen.findByText('m.xml downloaded.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: '2. Download vouchers' }));
    expect(await screen.findByText('v.xml downloaded.')).toBeInTheDocument();
    expect(saved.map((s) => s.name)).toEqual(['m.xml', 'v.xml']);
    expect(calls(fetch).some((c) => /file\?kind=vouchers&from=\d{4}-\d\d-01&to=/.test(c))).toBe(true);
  });

  it('has nothing to download for an empty period', async () => {
    renderScreen(<TallyUploadPage />, T, [['GET', '/api/tally?*', tally({ vouchers: [], types: [], ledgers: [], canDownload: false })]]);
    expect(await screen.findByText(/Nothing to send/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: '1. Download ledgers' })).toBeDisabled();
  });

  it('needs the plan', async () => {
    renderScreen(<TallyUploadPage />, T, [['GET', '/api/tally?*', refused()]]);
    expect(await screen.findByRole('link', { name: 'See the plans' })).toBeInTheDocument();
  });
});
