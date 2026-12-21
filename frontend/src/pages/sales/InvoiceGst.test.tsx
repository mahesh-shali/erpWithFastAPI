import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { Billing, GstDocument, InvoiceGst, PlanPayment, SalesInvoice } from '../../api/client';
import { PermissionsProvider } from '../../auth/PermissionsContext';
import { calls, demoUser, jsonResponse, mockApi, perm, renderScreen, renderWithProviders, signIn, type Route } from '../../test/utils';
import { BillingTab } from '../settings/BillingTab';
import { InvoiceGstPanel, PrintedGstDetails } from './InvoiceGst';

const invoice = (over: Partial<SalesInvoice> = {}) => ({
  id: 'i1', number: 'SI-00001', status: 'Submitted', invoiceDate: '2026-12-17', shippingAddress: null, ...over,
}) as SalesInvoice;
const gst = (over: Partial<InvoiceGst> = {}): InvoiceGst => ({
  eInvoiceUnlocked: true, eWayBillUnlocked: true, ready: true, testMode: false, needsDeliveryPlace: false, eInvoice: null, eWayBill: null, ...over,
});
const doc = (over: Partial<GstDocument> = {}): GstDocument => ({
  id: 'g1', kind: 'E-Invoice', status: 'Generated', number: 'irn-123', ackNo: '112', registeredAt: new Date().toISOString(), validUntil: null, signedQr: 'signed',
  transport: null, error: null, isTest: false, cancelledAt: null, cancelReason: null, ...over,
});
const rights = [perm('sales-invoices', 'VRWUD')];
const GST = '/api/sales-invoices/i1/gst';
const panel = (g: InvoiceGst, routes: Route[] = [], inv = invoice(), pages = rights) =>
  renderScreen(<InvoiceGstPanel invoice={inv} />, pages, [['GET', GST, g], ...routes]);
const sent = (spy: ReturnType<typeof panel>['fetch'], url: string) =>
  JSON.parse(String(spy.mock.calls.find(([u, i]) => String(u) === url && i?.method === 'POST')![1]!.body));

beforeEach(() => { vi.spyOn(window, 'confirm').mockReturnValue(true); });
afterEach(() => { vi.restoreAllMocks(); localStorage.clear(); });

describe('E-invoice and e-way bill buttons', () => {
  it('are locked on the free plan and lead an administrator to the plans', async () => {
    panel(gst({ eInvoiceUnlocked: false, eWayBillUnlocked: false }));
    expect(await screen.findByRole('link', { name: /E-Invoice/ })).toHaveAttribute('href', '/settings/billing');
    expect(screen.getByRole('link', { name: /E-Way Bill/ })).toHaveAttribute('href', '/settings/billing');
    expect(screen.getByText(/need the Pro or Pro Max plan/)).toBeInTheDocument();
  });

  it('are locked without a link for everyone else', async () => {
    mockApi([['GET', '/api/me/permissions', { role: 'Manager', pages: rights }], ['GET', GST, gst({ eInvoiceUnlocked: false, eWayBillUnlocked: false })]]);
    signIn({ ...demoUser, role: 'Manager' });
    renderWithProviders(<PermissionsProvider><InvoiceGstPanel invoice={invoice()} /></PermissionsProvider>);
    expect(await screen.findByRole('button', { name: /E-Invoice/ })).toBeDisabled();
    expect(screen.getByText(/Ask your administrator/)).toBeInTheDocument();
  });

  it('wait until the invoice is issued and the provider is connected', async () => {
    panel(gst(), [], invoice({ status: 'Draft' }));
    expect(await screen.findByRole('button', { name: 'E-Invoice' })).toBeDisabled();
    expect(screen.getByText('Issue the invoice first.')).toBeInTheDocument();
  });

  it('register an e-invoice and show its number', async () => {
    const { fetch } = panel(gst(), [['POST', '/api/sales-invoices/i1/e-invoice', gst({ eInvoice: doc() })]]);
    await userEvent.click(await screen.findByRole('button', { name: 'E-Invoice' }));
    expect(await screen.findByText(/irn-123/)).toBeInTheDocument();
    expect(calls(fetch)).toContain('POST /api/sales-invoices/i1/e-invoice');
    expect(screen.queryByRole('button', { name: 'E-Invoice' })).toBeNull();
    expect(screen.getByRole('button', { name: 'Cancel e-invoice' })).toBeInTheDocument();
  });

  it('show why the portal refused', async () => {
    let refused = false;
    panel(gst(), [
      ['POST', '/api/sales-invoices/i1/e-invoice', () => { refused = true; return jsonResponse({ title: 'Invalid PIN' }, 400); }],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'E-Invoice' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Invalid PIN');
    expect(refused).toBe(true);
  });

  it('ask for the transport and the delivery place of an e-way bill', async () => {
    const { fetch } = panel(gst({ needsDeliveryPlace: true }),
      [['POST', '/api/sales-invoices/i1/eway-bill', gst({ eWayBill: doc({ kind: 'E-Way Bill', number: '321009218808' }) })]],
      invoice({ shippingAddress: 'Dock 4\nChennai' }));
    await userEvent.click(await screen.findByRole('button', { name: 'E-Way Bill' }));
    const form = screen.getByRole('form', { name: 'E-way bill' });
    expect(within(form).getByLabelText('Delivery address')).toHaveValue('Dock 4, Chennai');
    await userEvent.type(within(form).getByLabelText('Vehicle no.'), 'MH12AB1234');
    await userEvent.type(within(form).getByLabelText('Delivery city'), 'Chennai');
    await userEvent.type(within(form).getByLabelText('Delivery PIN code'), '600001');
    await userEvent.type(within(form).getByLabelText('Delivery state'), 'Tamil Nadu');
    await userEvent.click(within(form).getByRole('button', { name: 'Generate e-way bill' }));
    expect(await screen.findByText(/321009218808/)).toBeInTheDocument();
    expect(sent(fetch, '/api/sales-invoices/i1/eway-bill')).toMatchObject({
      mode: 'Road', distanceKm: 0, vehicleNo: 'MH12AB1234', deliverTo: { address: 'Dock 4, Chennai', city: 'Chennai', postalCode: '600001', state: 'Tamil Nadu' },
    });
  });

  it('cancel with a reason', async () => {
    const { fetch } = panel(gst({ eInvoice: doc() }), [['POST', '/api/sales-invoices/i1/e-invoice/cancel', gst({ eInvoice: doc({ status: 'Cancelled' }) })]]);
    await userEvent.click(await screen.findByRole('button', { name: 'Cancel e-invoice' }));
    await userEvent.type(screen.getByLabelText('Remarks'), 'wrong item');
    await userEvent.click(screen.getByRole('button', { name: 'Cancel this e-invoice' }));
    expect(await screen.findByText('E-invoice cancelled.')).toBeInTheDocument();
    expect(sent(fetch, '/api/sales-invoices/i1/e-invoice/cancel')).toEqual({ reason: 'Data entry mistake', remarks: 'wrong item' });
  });

  it('print the IRN with its QR code, and mark test documents', async () => {
    renderScreen(<PrintedGstDetails eInvoice={doc({ isTest: true })} eWayBill={doc({ kind: 'E-Way Bill', status: 'Cancelled', number: '999' })} />, rights);
    expect(screen.getByText('irn-123')).toBeInTheDocument();
    expect(screen.getByText(/NO LEGAL VALUE/)).toBeInTheDocument();
    expect(screen.queryByText('999')).toBeNull();
    expect(await screen.findByRole('img', { name: 'E-invoice QR code' })).toHaveAttribute('src', expect.stringMatching(/^data:image\/png/));
  });
});

const payment = (over: Partial<PlanPayment> = {}): PlanPayment => ({
  id: 'p1', plan: 'Pro', bundle: 'gst-documents', amount: 999, taxAmount: 179.82, total: 1178.82, status: 'Created', paymentUrl: 'https://rzp.io/i/x',
  providerPaymentId: null, createdAt: '2026-12-17T06:00:00Z', paidAt: null, periodStart: null, periodEnd: null, ...over,
});
const billing = (over: Partial<Billing> = {}): Billing => ({
  plan: 'Free', validUntil: null, periodDays: 30, gstPercent: 18, paymentsReady: true, testMode: false, provider: 'Razorpay',
  features: [['eway-bill', true], ['e-invoice', true], ['gstr1', false], ['tally-upload', false], ['bank-transactions', false]]
    .map(([key, available]) => ({ key: key as string, available: available as boolean, unlocked: false })),
  bundles: [{ key: 'gst-documents', features: ['eway-bill', 'e-invoice'], available: true }, { key: 'gst-filing', features: ['gstr1', 'tally-upload'], available: false }],
  offers: [{ plan: 'Pro', amount: 999, taxAmount: 179.82, total: 1178.82 }, { plan: 'ProMax', amount: 2499, taxAmount: 449.82, total: 2948.82 }],
  active: [], payments: [], gsp: { configured: true, testMode: false, simulated: false, hasToken: false, updatedAt: null }, ...over,
});
const paid = payment({ status: 'Paid', paymentUrl: null, periodStart: '2026-12-17T06:00:00Z', periodEnd: '2027-01-16T06:00:00Z' });

describe('Plan & billing', () => {
  it('offers the plans, opens the payment page and unlocks after the check', async () => {
    const { fetch } = renderScreen(<BillingTab />, rights, [['GET', '/api/billing', billing()],
      ['POST', '/api/billing/checkout', payment()], ['POST', '/api/billing/payments/p1/sync', paid]]);
    const pro = await screen.findByRole('region', { name: 'Pro plan' });
    expect(within(pro).getByRole('radio', { name: /E-way bill and e-invoice/ })).toBeChecked();
    expect(within(pro).getByRole('radio', { name: /GSTR-1 and Tally/ })).toBeDisabled();
    await userEvent.click(within(pro).getByRole('button', { name: 'Choose Pro' }));
    const link = await screen.findByRole('link', { name: 'Open the payment page' });
    expect(link).toHaveAttribute('href', 'https://rzp.io/i/x');
    expect(link).toHaveAttribute('rel', expect.stringContaining('noopener'));
    expect(sent(fetch, '/api/billing/checkout')).toEqual({ plan: 'Pro', bundle: 'gst-documents' });
    await userEvent.click(screen.getByRole('button', { name: /I've paid/ }));
    expect(await screen.findByRole('status')).toHaveTextContent('Payment received. Pro (E-way bill and e-invoice) is active until 16 Jan 2027');
    expect(screen.queryByRole('link', { name: 'Open the payment page' })).toBeNull();
  });

  it('has no payment page to open when payments are simulated', async () => {
    renderScreen(<BillingTab />, rights, [['GET', '/api/billing', billing({ provider: 'Simulated', testMode: true })],
      ['POST', '/api/billing/checkout', payment({ paymentUrl: 'http://localhost:5173/settings/billing?payment=p1' })],
      ['POST', '/api/billing/payments/p1/sync', paid]]);
    await userEvent.click(within(await screen.findByRole('region', { name: 'Pro plan' })).getByRole('button', { name: 'Choose Pro' }));
    expect(await screen.findByText(/Payments are simulated on this server/)).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Open the payment page' })).toBeNull();
    await userEvent.click(screen.getByRole('button', { name: /I've paid/ }));
    expect(await screen.findByRole('status')).toHaveTextContent('Payment received');
  });

  it('checks the payment when the payment page sends the user back', async () => {
    const { fetch } = renderScreen(<BillingTab />, rights, [['GET', '/api/billing', billing({ plan: 'Pro', validUntil: paid.periodEnd, payments: [paid],
      active: [{ plan: 'Pro', bundle: 'gst-documents', periodStart: paid.periodStart!, periodEnd: paid.periodEnd! }] })],
      ['POST', '/api/billing/payments/p1/sync', paid]], '/settings/billing?payment=p1&razorpay_payment_link_status=paid');
    expect(await screen.findByText(/Payment received/)).toBeInTheDocument();
    expect(calls(fetch).filter((c) => c.includes('/sync'))).toHaveLength(1);
    expect(screen.getByRole('button', { name: 'Renew Pro' })).toBeEnabled();
  });

  it('saves the GST provider token without ever showing it', async () => {
    const { fetch } = renderScreen(<BillingTab />, rights, [['GET', '/api/billing', billing()], ['PUT', '/api/billing/gsp-token', undefined]]);
    const input = await screen.findByLabelText('Access token');
    expect(input).toHaveAttribute('type', 'password');
    await userEvent.type(input, 'secret-token');
    await userEvent.click(screen.getByRole('button', { name: 'Save token' }));
    expect(await screen.findByText('Token saved.')).toBeInTheDocument();
    await waitFor(() => expect(input).toHaveValue(''));
    expect(calls(fetch)).toContain('PUT /api/billing/gsp-token');
  });

  it('in test mode explains how to pay and goes back to Free', async () => {
    const pro = billing({ plan: 'Pro', validUntil: paid.periodEnd, payments: [paid], testMode: true,
      active: [{ plan: 'Pro', bundle: 'gst-documents', periodStart: paid.periodStart!, periodEnd: paid.periodEnd! }],
      features: billing().features.map((f) => ({ ...f, available: true, unlocked: f.key === 'e-invoice' })) });
    const { fetch, unmount } = renderScreen(<BillingTab />, rights, [['GET', '/api/billing', pro],
      ['POST', '/api/billing/test/end-plans', billing({ testMode: true, payments: [paid] })]]);
    const box = await screen.findByRole('region', { name: 'Test mode' });
    expect(within(box).getByText(/Netbanking/)).toBeInTheDocument();
    expect(within(box).getByRole('row', { name: /^E-invoice/ })).toHaveTextContent('Open');
    await userEvent.click(within(box).getByRole('button', { name: 'Back to Free' }));
    expect(await screen.findByRole('status')).toHaveTextContent('on Free again');
    expect(calls(fetch)).toContain('POST /api/billing/test/end-plans');
    expect(within(box).getByRole('row', { name: /^E-invoice/ })).toHaveTextContent('Locked');
    expect(within(box).queryByRole('button', { name: 'Back to Free' })).toBeNull();
    unmount();
    renderScreen(<BillingTab />, rights, [['GET', '/api/billing', { ...pro, testMode: false }]]);
    await screen.findByRole('region', { name: 'Pro plan' });
    expect(screen.queryByRole('region', { name: 'Test mode' })).toBeNull();
  });

  it('says so when payments are not set up', async () => {
    renderScreen(<BillingTab />, rights, [['GET', '/api/billing', billing({ paymentsReady: false })]]);
    expect(await screen.findByText(/Payments are not set up/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Choose Pro Max' })).toBeDisabled();
  });
});
