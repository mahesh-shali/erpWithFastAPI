import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Route as RouterRoute, Routes } from 'react-router-dom';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { ChecklistQuestion, CustomerPo, Enquiry, Lead, Quotation } from '../../api/client';
import { calls, mockApi, perm, renderScreen, type Route } from '../../test/utils';
import { ChecklistsPage } from '../master/ChecklistsPage';
import { CustomerPoPage, CustomerPosPage } from './CustomerPoPages';
import { EnquiriesPage, EnquiryPage } from './EnquiryPages';
import { LeadPage, LeadsPage } from './LeadPages';
import { QuotationPage } from './QuotationPages';

afterEach(() => vi.restoreAllMocks());

const body = (spy: ReturnType<typeof mockApi>, method: string, url: string) =>
  JSON.parse(String(spy.mock.calls.find(([u, i]) => String(u) === url && i?.method === method)![1]!.body));
const paged = <T,>(items: T[]) => ({ items, page: 1, pageSize: 25, total: items.length });

const customers = [{ id: 'c1', name: 'Acme Traders', city: 'Pune' }];
const items = [{ id: 'fg', sku: 'FG-1', name: 'Valve', uom: 'NOS', stockQuantity: 2, unitPrice: 500, itemType: 'Finished Good', taxRate: 18, hsnCode: '8481' }];
const LOOKUPS: Route[] = [['GET', '/api/sales/lookups/customers', customers], ['GET', '/api/stock/items', items]];

const lead = (over: Partial<Lead> = {}): Lead => ({
  id: 'l1', number: 'LD/001/2026-27', companyName: 'Bharat Pumps', contactName: 'R. Shah', phone: '98200 00000', email: null, city: 'Nashik',
  state: 'Maharashtra', source: 'Trade fair', requirement: 'Valves for pumps', nextFollowUp: '2026-12-10', status: 'New', lostReason: null,
  customerId: null, customerName: null, createdBy: 'Demo Manager', createdAt: '', closedAt: null, enquiries: [], ...over,
});

const questions: ChecklistQuestion[] = [
  { id: 'k1', kind: 'Feasibility', question: 'Can we make it with our machines?', sortOrder: 10, isActive: true },
  { id: 'k2', kind: 'Feasibility', question: 'Is the raw material available?', sortOrder: 20, isActive: true },
];

const enquiry = (over: Partial<Enquiry> = {}): Enquiry => ({
  id: 'e1', number: 'EN/001/2026-27', customerId: 'c1', customerName: 'Acme Traders', leadId: 'l1', leadNumber: 'LD/001/2026-27',
  enquiryDate: '2026-12-05', customerRef: 'RFQ-12', requiredBy: '2027-01-15', remarks: null, status: 'Open', regretReason: null,
  feasibility: 'Pending', feasibilityRemarks: null, feasibilityBy: null, feasibilityAt: null, createdBy: 'Demo Manager', createdAt: '',
  closedAt: null,
  lines: [
    { id: 'el1', lineNo: 1, productId: 'fg', sku: 'FG-1', productName: 'Valve', uom: 'NOS', description: null, quantity: 20, targetRate: 450 },
    { id: 'el2', lineNo: 2, productId: null, sku: null, productName: null, uom: null, description: 'Gasket 40 mm', quantity: 20, targetRate: null },
  ],
  feasibilityAnswers: [], quotations: [], ...over,
});

function at(route: string, pages: ReturnType<typeof perm>[], routes: Route[]) {
  return renderScreen(<Routes>
    <RouterRoute path="/sales/leads/:id" element={<LeadPage />} />
    <RouterRoute path="/sales/enquiries/:id" element={<EnquiryPage />} />
    <RouterRoute path="/sales/quotations/:id" element={<QuotationPage />} />
    <RouterRoute path="/sales/customer-po/:id" element={<CustomerPoPage />} />
  </Routes>, pages, [...LOOKUPS, ...routes], route);
}

describe('Leads', () => {
  it('lists leads, flags due follow-ups and filters them', async () => {
    const { fetch } = renderScreen(<LeadsPage />, [perm('leads', 'VRW')], [['GET', '/api/leads*', paged([{
      id: 'l1', number: 'LD/001/2026-27', companyName: 'Bharat Pumps', contactName: 'R. Shah', phone: null, source: 'Trade fair',
      nextFollowUp: '2026-12-01', followUpDue: true, status: 'Contacted', createdAt: '' }])]]);
    const row = (await screen.findByRole('link', { name: 'LD/001/2026-27' })).closest('tr')!;
    expect(row).toHaveTextContent('Bharat Pumps');
    await userEvent.click(screen.getByRole('checkbox', { name: 'Follow-up due' }));
    expect(calls(fetch)).toContain('GET /api/leads?followUpDue=true&page=1&pageSize=25');
    expect(screen.getByRole('link', { name: 'New lead' })).toHaveAttribute('href', '/sales/leads/new');
  });

  it('saves a new lead', async () => {
    const { fetch } = at('/sales/leads/new', [perm('leads', 'VRWU')], [
      ['POST', '/api/leads', lead()], ['GET', '/api/leads/l1', lead()],
    ]);
    await userEvent.type(screen.getByLabelText('Company'), 'Bharat Pumps');
    await userEvent.type(screen.getByLabelText('City'), 'Nashik');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByRole('status')).toHaveTextContent('Saved.');
    expect(body(fetch, 'POST', '/api/leads')).toMatchObject({ companyName: 'Bharat Pumps', city: 'Nashik', status: 'New', email: null });
  });

  it('converting creates the customer, then offers the enquiry', async () => {
    const converted = lead({ status: 'Converted', customerId: 'c9', customerName: 'Bharat Pumps', closedAt: '2026-12-06T10:00:00Z' });
    const { fetch } = at('/sales/leads/l1', [perm('leads', 'VRWU'), perm('enquiries', 'VRW')], [
      ['GET', '/api/leads/l1', lead()], ['POST', '/api/leads/l1/convert', converted],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Convert to customer' }));
    await screen.findByRole('option', { name: 'Link to Acme Traders · Pune' });
    await userEvent.click(screen.getByRole('button', { name: 'Convert' }));
    expect(await screen.findByRole('status')).toHaveTextContent('Converted');
    expect(body(fetch, 'POST', '/api/leads/l1/convert')).toEqual({ customerId: null });
    expect(screen.getByRole('link', { name: 'New enquiry' })).toHaveAttribute('href', '/sales/enquiries/new?customerId=c9&leadId=l1');
    expect(screen.queryByRole('button', { name: 'Convert to customer' })).toBeNull();
  });

  it('marking it lost asks why', async () => {
    const { fetch } = at('/sales/leads/l1', [perm('leads', 'VRWU')], [
      ['GET', '/api/leads/l1', lead()], ['POST', '/api/leads/l1/lost', lead({ status: 'Lost', lostReason: 'Bought elsewhere' })],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Mark lost' }));
    await userEvent.type(screen.getByLabelText('Why was it lost?'), 'Bought elsewhere');
    await userEvent.click(screen.getAllByRole('button', { name: 'Mark lost' }).at(-1)!);
    expect(await screen.findByRole('note')).toHaveTextContent('Lost: Bought elsewhere');
    expect(body(fetch, 'POST', '/api/leads/l1/lost')).toEqual({ reason: 'Bought elsewhere' });
  });
});

describe('Customer enquiries', () => {
  it('lists enquiries with feasibility and filters', async () => {
    const { fetch } = renderScreen(<EnquiriesPage />, [perm('enquiries', 'VRW')], [['GET', '/api/enquiries*', paged([{
      id: 'e1', number: 'EN/001/2026-27', customerName: 'Acme Traders', enquiryDate: '2026-12-05', customerRef: 'RFQ-12', requiredBy: null,
      status: 'Open', feasibility: 'Feasible', lineCount: 2, createdAt: '' }])]]);
    const row = (await screen.findByRole('link', { name: 'EN/001/2026-27' })).closest('tr')!;
    expect(row).toHaveTextContent('RFQ-12');
    expect(row).toHaveTextContent('Feasible');
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Feasibility' }), 'Pending');
    expect(calls(fetch)).toContain('GET /api/enquiries?feasibility=Pending&page=1&pageSize=25');
  });

  it('from a converted lead: the customer is filled in; items can be described when not in the master', async () => {
    const { fetch } = at('/sales/enquiries/new?customerId=c1&leadId=l1', [perm('enquiries', 'VRWU')], [
      ['POST', '/api/enquiries', enquiry()], ['GET', '/api/enquiries/e1', enquiry()], ['GET', '/api/checklists*', questions],
    ]);
    await screen.findByRole('option', { name: 'FG-1 · Valve' });
    expect(screen.getByRole('combobox', { name: 'Customer' })).toHaveValue('c1');
    await userEvent.type(screen.getByLabelText('Their ref. (RFQ no.)'), 'RFQ-12');
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Item 1' }), 'fg');
    await userEvent.clear(screen.getByRole('spinbutton', { name: 'Quantity 1' }));
    await userEvent.type(screen.getByRole('spinbutton', { name: 'Quantity 1' }), '20');
    await userEvent.type(screen.getByRole('spinbutton', { name: 'Target rate 1' }), '450');
    await userEvent.click(screen.getByRole('button', { name: '+ Add item' }));
    await userEvent.type(screen.getByLabelText('Description 2'), 'Gasket 40 mm');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByRole('status')).toHaveTextContent('Saved.');
    expect(body(fetch, 'POST', '/api/enquiries')).toMatchObject({
      customerId: 'c1', leadId: 'l1', customerRef: 'RFQ-12', lines: [
        { productId: 'fg', description: null, quantity: 20, targetRate: 450 },
        { productId: null, description: 'Gasket 40 mm', quantity: 1, targetRate: null },
      ],
    });
  });

  it('the feasibility study answers the master questions; a No needs a remark; then a quotation can be made', async () => {
    let current = enquiry();
    const { fetch } = at('/sales/enquiries/e1', [perm('enquiries', 'VRWU'), perm('quotations', 'VRW'), perm('leads', 'VR')], [
      ['GET', '/api/enquiries/e1', () => current], ['GET', '/api/checklists*', questions],
      ['PUT', '/api/enquiries/e1/feasibility', () => (current = enquiry({
        feasibility: 'Feasible', feasibilityBy: 'Demo Manager', feasibilityAt: '2026-12-06T10:00:00Z',
        feasibilityAnswers: [
          { lineNo: 1, questionId: 'k1', question: questions[0].question, answer: 'Yes', remarks: null },
          { lineNo: 2, questionId: 'k2', question: questions[1].question, answer: 'No', remarks: 'Buy from new vendor' },
        ],
      }))],
    ]);
    const study = await screen.findByRole('region', { name: 'Feasibility study' });
    expect(screen.getByRole('link', { name: 'LD/001/2026-27' })).toHaveAttribute('href', '/sales/leads/l1');
    expect(screen.queryByRole('link', { name: 'Make quotation' })).toBeNull();
    await within(study).findByText('Is the raw material available?');
    await userEvent.selectOptions(within(study).getByRole('combobox', { name: 'Answer 1' }), 'Yes');
    await userEvent.selectOptions(within(study).getByRole('combobox', { name: 'Answer 2' }), 'No');
    await userEvent.click(within(study).getByRole('radio', { name: 'Feasible' }));
    const record = within(study).getByRole('button', { name: 'Record feasibility' });
    expect(record).toBeDisabled();
    await userEvent.type(within(study).getByLabelText('Remarks 2'), 'Buy from new vendor');
    expect(record).toBeEnabled();
    await userEvent.click(record);
    expect(await screen.findByRole('status')).toHaveTextContent('feasible');
    expect(body(fetch, 'PUT', '/api/enquiries/e1/feasibility')).toEqual({
      result: 'Feasible', remarks: null, answers: [
        { questionId: 'k1', question: 'Can we make it with our machines?', answer: 'Yes', remarks: null },
        { questionId: 'k2', question: 'Is the raw material available?', answer: 'No', remarks: 'Buy from new vendor' },
      ],
    });
    expect(screen.getByRole('link', { name: 'Make quotation' })).toHaveAttribute('href', '/sales/quotations/new?enquiryId=e1');
  });

  it('regretting asks why and closes the enquiry', async () => {
    const { fetch } = at('/sales/enquiries/e1', [perm('enquiries', 'VRWU')], [
      ['GET', '/api/enquiries/e1', enquiry()], ['GET', '/api/checklists*', questions],
      ['POST', '/api/enquiries/e1/regret', enquiry({ status: 'Regretted', regretReason: 'Outside our range' })],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Regret' }));
    await userEvent.type(screen.getByLabelText('Why are we not quoting?'), 'Outside our range');
    await userEvent.click(screen.getAllByRole('button', { name: 'Regret' }).at(-1)!);
    expect(await screen.findByRole('note')).toHaveTextContent('Regretted: Outside our range');
    expect(body(fetch, 'POST', '/api/enquiries/e1/regret')).toEqual({ reason: 'Outside our range' });
    expect(screen.queryByRole('button', { name: 'Save' })).toBeNull();
  });
});

describe('Quotation from an enquiry', () => {
  const saved: Quotation = {
    id: 'q1', number: 'QT/001/2026-27', customerId: 'c1', customerName: 'Acme Traders', quoteDate: '2026-12-06', validUntil: null,
    enquiryRef: 'RFQ-12', paymentTerms: null, deliveryTerms: null, remarks: null, status: 'Open', lostReason: null, approvalStatus: 'Pending',
    approvedBy: null, approvedAt: null, approvalRemarks: null, subTotal: 9000, taxTotal: 1620, grandTotal: 10620, isExpired: false,
    createdBy: null, createdAt: '', closedAt: null, lines: [], customerPos: [], enquiryId: 'e1', enquiryNumber: 'EN/001/2026-27',
  };

  it('starts from the enquiry: its customer, items at the target rate, and its reference', async () => {
    const { fetch } = at('/sales/quotations/new?enquiryId=e1', [perm('quotations', 'VRWU'), perm('enquiries', 'VR')], [
      ['GET', '/api/enquiries/e1', enquiry({ feasibility: 'Feasible' })],
      ['POST', '/api/quotations', saved], ['GET', '/api/quotations/q1', saved],
    ]);
    expect(await screen.findByRole('link', { name: 'EN/001/2026-27' })).toHaveAttribute('href', '/sales/enquiries/e1');
    await screen.findByRole('option', { name: 'FG-1 · Valve' });
    await vi.waitFor(() => expect(screen.getByRole('spinbutton', { name: 'Rate 1' })).toHaveValue(450));
    expect(screen.getByRole('combobox', { name: 'Customer' })).toHaveValue('c1');
    expect(screen.getByRole('combobox', { name: 'Customer' })).toBeDisabled();
    expect(screen.getByLabelText('Enquiry ref.')).toHaveValue('RFQ-12');
    expect(screen.getByRole('note')).toHaveTextContent('Gasket 40 mm');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    await vi.waitFor(() => expect(calls(fetch)).toContain('POST /api/quotations'));
    expect(body(fetch, 'POST', '/api/quotations')).toMatchObject({
      customerId: 'c1', enquiryId: 'e1', enquiryRef: 'RFQ-12', lines: [{ productId: 'fg', quantity: 20, rate: 450, taxRate: 18 }],
    });
  });
});

describe('Checklists master', () => {
  it('offers the standard questions when a checklist is empty', async () => {
    let rows: ChecklistQuestion[] = [];
    const { fetch } = renderScreen(<ChecklistsPage />, [perm('checklists', 'VRWUD')], [
      ['GET', '/api/checklists*', () => rows],
      ['POST', '/api/checklists/standard', () => (rows = questions)],
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Add standard questions' }));
    expect(await screen.findByText('Is the raw material available?')).toBeInTheDocument();
    expect(body(fetch, 'POST', '/api/checklists/standard')).toEqual({ kind: 'Feasibility' });
  });

  it('adds, deactivates and switches checklists', async () => {
    const { fetch } = renderScreen(<ChecklistsPage />, [perm('checklists', 'VRWUD')], [
      ['GET', '/api/checklists*', questions],
      ['POST', '/api/checklists', { ...questions[0], id: 'k3', question: 'Is the tolerance achievable?', sortOrder: 30 }],
      ['PUT', '/api/checklists/k1', { ...questions[0], isActive: false }],
    ]);
    await screen.findByText('Can we make it with our machines?');
    await userEvent.click(screen.getByRole('button', { name: 'Add question' }));
    await userEvent.type(screen.getByLabelText('Question'), 'Is the tolerance achievable?');
    expect(screen.getByRole('spinbutton', { name: 'Order' })).toHaveValue(30);
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    await vi.waitFor(() => expect(calls(fetch)).toContain('POST /api/checklists'));
    expect(body(fetch, 'POST', '/api/checklists')).toEqual({ kind: 'Feasibility', question: 'Is the tolerance achievable?', sortOrder: 30, isActive: true });
    await userEvent.click(screen.getAllByRole('button', { name: 'Deactivate' })[0]);
    expect(body(fetch, 'PUT', '/api/checklists/k1')).toMatchObject({ isActive: false });
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Checklist' }), 'Risk Analysis');
    expect(calls(fetch)).toContain('GET /api/checklists?kind=Risk+Analysis');
  });

  it('read-only users only see the questions', async () => {
    renderScreen(<ChecklistsPage />, [perm('checklists', 'VR')], [['GET', '/api/checklists*', questions]]);
    await screen.findByText('Can we make it with our machines?');
    expect(screen.queryByRole('button', { name: 'Add question' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Edit' })).toBeNull();
  });
});

const reviewQs: ChecklistQuestion[] = [
  { id: 'r1', kind: 'Contract Review', question: 'Are quantity, price and delivery date as quoted?', sortOrder: 10, isActive: true },
];
const riskQs: ChecklistQuestion[] = [{ id: 'x1', kind: 'Risk Analysis', question: 'Is any material single-source?', sortOrder: 10, isActive: true }];
const po = (over: Partial<CustomerPo> = {}): CustomerPo => ({
  id: 'po1', number: 'CPO-00001', customerId: 'c1', customerName: 'Acme Traders', customerPoNo: 'ACME/77', poDate: '2026-12-02',
  deliveryDate: null, status: 'Confirmed', approvalStatus: 'Authorized', approvedBy: 'Demo Admin', approvedAt: '2026-12-02T10:00:00Z',
  approvalRemarks: null, remarks: null, subTotal: 5000, taxTotal: 900, grandTotal: 5900, createdAt: '', confirmedAt: '', completedAt: null,
  cancelledAt: null, lines: [], workOrders: [], invoices: [], contractReview: null, riskAnalysis: null, ...over,
});
const CHECKLIST_ROUTES: Route[] = [
  ['GET', '/api/checklists?kind=Contract+Review&activeOnly=true', reviewQs], ['GET', '/api/checklists?kind=Risk+Analysis&activeOnly=true', riskQs],
];

describe('Contract review and risk analysis on a customer P.O.', () => {
  it('a confirmed P.O. is reviewed (deviations need remarks), then its risk analysed', async () => {
    let current = po();
    const { fetch } = at('/sales/customer-po/po1', [perm('customer-pos', 'VRWU')], [
      ...CHECKLIST_ROUTES, ['GET', '/api/customer-pos/po1', () => current],
      ['PUT', '/api/customer-pos/po1/contract-review', () => (current = po({ contractReview: {
        result: 'Accepted with Deviations', remarks: 'Two lots', by: 'Demo Manager', at: '2026-12-03T10:00:00Z',
        answers: [{ lineNo: 1, questionId: 'r1', question: reviewQs[0].question, answer: 'Yes', remarks: null }] } }))],
      ['PUT', '/api/customer-pos/po1/risk-analysis', () => (current = { ...current, riskAnalysis: {
        result: 'Low', remarks: null, by: 'Demo Manager', at: '2026-12-03T11:00:00Z',
        answers: [{ lineNo: 1, questionId: 'x1', question: riskQs[0].question, answer: 'N/A', remarks: null }] } })],
    ]);
    const review = await screen.findByRole('region', { name: 'Contract review' });
    expect(screen.queryByRole('region', { name: 'Risk analysis' })).toBeNull();
    await within(review).findByText('Are quantity, price and delivery date as quoted?');
    await userEvent.selectOptions(within(review).getByRole('combobox', { name: 'Answer 1' }), 'Yes');
    await userEvent.click(within(review).getByRole('radio', { name: 'Accepted with Deviations' }));
    const record = within(review).getByRole('button', { name: 'Record contract review' });
    expect(record).toBeDisabled();
    await userEvent.type(within(review).getByLabelText('Remarks'), 'Two lots');
    await userEvent.click(record);
    expect(await screen.findByRole('status')).toHaveTextContent('risk analysis next');
    expect(body(fetch, 'PUT', '/api/customer-pos/po1/contract-review')).toEqual({
      result: 'Accepted with Deviations', remarks: 'Two lots',
      answers: [{ questionId: 'r1', question: 'Are quantity, price and delivery date as quoted?', answer: 'Yes', remarks: null }],
    });
    expect(screen.getByText(/Contract review by Demo Manager/)).toHaveTextContent('Two lots');

    const risk = await screen.findByRole('region', { name: 'Risk analysis' });
    await within(risk).findByText('Is any material single-source?');
    await userEvent.selectOptions(within(risk).getByRole('combobox', { name: 'Answer 1' }), 'N/A');
    await userEvent.click(within(risk).getByRole('radio', { name: 'High' }));
    expect(within(risk).getByRole('button', { name: 'Record risk analysis' })).toBeDisabled();
    await userEvent.click(within(risk).getByRole('radio', { name: 'Low' }));
    await userEvent.click(within(risk).getByRole('button', { name: 'Record risk analysis' }));
    await vi.waitFor(() => expect(calls(fetch)).toContain('PUT /api/customer-pos/po1/risk-analysis'));
    expect(body(fetch, 'PUT', '/api/customer-pos/po1/risk-analysis')).toMatchObject({ result: 'Low', remarks: null });
    expect(await screen.findByText(/Risk analysis by Demo Manager/)).toBeInTheDocument();
  });

  it('without update rights the recorded review is shown read-only; a draft has none', async () => {
    at('/sales/customer-po/po1', [perm('customer-pos', 'VR')], [['GET', '/api/customer-pos/po1', po({ contractReview: {
      result: 'Accepted', remarks: null, by: 'Demo Manager', at: null,
      answers: [{ lineNo: 1, questionId: 'r1', question: reviewQs[0].question, answer: 'Yes', remarks: null }] } })]]);
    const review = await screen.findByRole('region', { name: 'Contract review' });
    expect(within(review).getByRole('table')).toHaveTextContent('Yes');
    expect(within(review).queryByRole('button', { name: 'Record contract review' })).toBeNull();
    expect(screen.getByRole('region', { name: 'Risk analysis' })).toHaveTextContent('Not recorded yet');
  });

  it('a draft P.O. shows no review yet', async () => {
    at('/sales/customer-po/po1', [perm('customer-pos', 'VRWU')], [['GET', '/api/customer-pos/po1',
      po({ status: 'Draft', approvalStatus: 'Pending', approvedBy: null })]]);
    await screen.findByRole('heading', { level: 1, name: /CPO-00001/ });
    expect(screen.queryByRole('region', { name: 'Contract review' })).toBeNull();
  });

  it('the list shows the review result and risk level', async () => {
    renderScreen(<CustomerPosPage />, [perm('customer-pos', 'VR')], [['GET', '/api/customer-pos*', paged([{
      id: 'po1', number: 'CPO-00001', customerName: 'Acme Traders', customerPoNo: 'ACME/77', poDate: '2026-12-02', deliveryDate: null,
      status: 'Confirmed', approvalStatus: 'Authorized', lineCount: 1, grandTotal: 5900, orderedQty: 10, producedQty: 0, invoicedQty: 0,
      createdAt: '', contractReview: 'Accepted', riskLevel: 'Medium' }])]]);
    const row = (await screen.findByRole('link', { name: 'CPO-00001' })).closest('tr')!;
    expect(row).toHaveTextContent('Accepted');
    expect(row).toHaveTextContent('Medium risk');
  });
});
