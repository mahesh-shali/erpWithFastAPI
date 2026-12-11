import { useCallback, useEffect, useMemo, useState, type FormEvent } from 'react';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import {
  api, type ContractReviewResult, type CustomerPo, type CustomerPoAmendment, type CustomerPoLine, type CustomerPoSummary, type PagedResult,
  type RiskLevel, type UpsertCustomerPo,
} from '../../api/client';
import { usePermissions } from '../../auth/PermissionsContext';
import { errorText, fmtDate, inr, num, today } from '../inventory/format';
import { ChecklistEditor } from './ChecklistEditor';
import { lineMaths } from './InvoicePages';
import { DC_ROUTE, DocPill, PROFORMA_ROUTE, INVOICE_ROUTE, PO_ROUTE, Pager, QUOTATION_ROUTE, WO_ROUTE, useDocAction, useSalesLookups } from './shared';

const PAGE = 'customer-pos';
const APPROVAL_TYPE = 'customer-po';
const REVIEW_RESULTS = ['Accepted', 'Accepted with Deviations', 'Not Accepted'];
const RISK_LEVELS = ['Low', 'Medium', 'High'];

/** Sales › Orders › Customer P.O.: purchase orders received from customers. */
export function CustomerPosPage() {
  const { can } = usePermissions();
  const [f, setF] = useState({ status: '', approval: '', search: '', page: 1 });
  const [search, setSearch] = useState('');
  const [data, setData] = useState<PagedResult<CustomerPoSummary> | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => { const t = setTimeout(() => setF((x) => (x.search === search ? x : { ...x, search, page: 1 })), 300); return () => clearTimeout(t); }, [search]);
  useEffect(() => {
    let alive = true;
    api.customerPos(f).then((d) => alive && setData(d)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [f]);

  return (
    <>
      <div className="page-head">
        <h1>Customer P.O.</h1>
        {can(PAGE, 'write') && <Link className="button" to={`${PO_ROUTE}/new`}>New P.O.</Link>}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      <div className="card toolbar">
        <label>Status
          <select aria-label="Status" value={f.status} onChange={(e) => setF({ ...f, status: e.target.value, page: 1 })}>
            <option value="">All</option><option>Draft</option><option>Confirmed</option><option>Completed</option><option>Cancelled</option>
          </select>
        </label>
        <label>Approval
          <select aria-label="Approval" value={f.approval} onChange={(e) => setF({ ...f, approval: e.target.value, page: 1 })}>
            <option value="">All</option><option>Pending</option><option>Authorized</option><option>Rejected</option>
          </select>
        </label>
        <label className="grow">Search<input type="search" placeholder="P.O. number, customer or their P.O. no." value={search}
          onChange={(e) => setSearch(e.target.value)} /></label>
      </div>
      <div className="card table-wrap">
        <table aria-label="Customer P.O.s">
          <thead>
            <tr><th>Number</th><th>Date</th><th>Customer</th><th>Customer P.O. no.</th><th>Delivery</th>
              <th className="num">Ordered</th><th className="num">Produced</th><th className="num">Invoiced</th><th className="num">Total</th><th>Approval</th><th>Review</th><th>Status</th></tr>
          </thead>
          <tbody>
            {data?.items.map((p) => (
              <tr key={p.id}>
                <td><Link to={`${PO_ROUTE}/${p.id}`}>{p.number}</Link></td>
                <td>{fmtDate(p.poDate)}</td><td>{p.customerName}</td><td>{p.customerPoNo}</td>
                <td>{p.deliveryDate ? fmtDate(p.deliveryDate) : '—'}</td>
                <td className="num">{num.format(p.orderedQty)}</td><td className="num">{num.format(p.producedQty)}</td>
                <td className="num">{num.format(p.invoicedQty)}</td><td className="num">{inr.format(p.grandTotal)}</td>
                <td><DocPill status={p.approvalStatus} /></td>
                <td>{p.contractReview ? <><DocPill status={p.contractReview} />{p.riskLevel && <> <DocPill status={`risk-${p.riskLevel}`} label={`${p.riskLevel} risk`} /></>}</> : '—'}</td>
                <td><DocPill status={p.status} /></td>
              </tr>
            ))}
          </tbody>
        </table>
        {data && data.items.length === 0 && <p className="hint">No customer P.O.s yet.</p>}
        {data && <Pager page={f.page} total={data.total} pageSize={data.pageSize} onPage={(page) => setF({ ...f, page })} />}
      </div>
    </>
  );
}

/** `key` keeps each row's identity when a line above it is removed; `lineId` is the saved P.O. line (sent on an amendment). */
interface LineForm { key: number; lineId?: string; productId: string; quantity: string; rate: string; taxRate: string }
let nextKey = 0;
const emptyLine = (): LineForm => ({ key: ++nextKey, productId: '', quantity: '1', rate: '', taxRate: '' });
const toLine = (l: { productId: string; quantity: number; rate: number; taxRate: number }, lineId?: string): LineForm =>
  ({ key: ++nextKey, lineId, productId: l.productId, quantity: String(l.quantity), rate: String(l.rate), taxRate: String(l.taxRate) });
/** Already produced, dispatched or invoiced on a line: an amendment can't take the quantity below it. */
const doneOn = (l: CustomerPoLine) => Math.max(l.producedQty, l.dispatchedQty, l.invoicedQty);

/**
 * /sales/customer-po/new and /:id — edit a draft (it waits for authorisation); whoever may approve authorizes or rejects it
 * here or in Planning › Authorisation; authorized = confirmed, then work orders and invoices are raised from it.
 */
export function CustomerPoPage() {
  const { id } = useParams();
  const [params] = useSearchParams();
  const isNew = !id || id === 'new';
  const quotationId = isNew ? params.get('quotationId') : null;
  const [fromQuotation, setFromQuotation] = useState<{ id: string; number: string } | null>(null);
  const navigate = useNavigate();
  const { can } = usePermissions();
  const { customers, items, lookupError } = useSalesLookups({ customers: true, items: true });
  const [po, setPo] = useState<CustomerPo | null>(null);
  const [form, setForm] = useState({ customerId: '', customerPoNo: '', poDate: today(), deliveryDate: '', remarks: '' });
  const [lines, setLines] = useState<LineForm[]>([emptyLine()]);
  const [rejecting, setRejecting] = useState<string | null>(null);
  // Changing a confirmed P.O.: an amendment, authorized again before anything more is raised from it.
  const [amending, setAmending] = useState(false);
  const [reason, setReason] = useState('');
  const { busy, error, setError, notice, act } = useDocAction();

  const fill = useCallback((p: CustomerPo) => {
    setPo(p);
    setForm({ customerId: p.customerId, customerPoNo: p.customerPoNo, poDate: p.poDate, deliveryDate: p.deliveryDate ?? '', remarks: p.remarks ?? '' });
    setLines(p.lines.map((l) => toLine(l, l.id)));
    setAmending(false);
  }, []);
  useEffect(() => { if (!isNew) api.customerPo(id!).then(fill).catch((e) => setError(errorText(e))); }, [id, isNew, fill, setError]);
  // Made from a quotation: its customer and lines (at the quoted rates) are filled in.
  useEffect(() => {
    if (!quotationId) return;
    api.quotation(quotationId).then((q) => {
      setFromQuotation({ id: q.id, number: q.number });
      setForm((f) => ({ ...f, customerId: q.customerId, remarks: f.remarks || (q.enquiryRef ? `Against enquiry ${q.enquiryRef}` : '') }));
      setLines(q.lines.map((l) => toLine(l)));
    }).catch((e) => setError(errorText(e)));
  }, [quotationId, setError]);

  const editable = isNew ? can(PAGE, 'write') : (po?.status === 'Draft' || amending) && can(PAGE, 'update');
  // A confirmed P.O. whose amendment isn't authorized yet: nothing is raised from it meanwhile.
  const held = po?.status === 'Confirmed' && po.approvalStatus !== 'Authorized';
  const amendmentNo = po?.amendmentNo ?? 0;
  const latest: CustomerPoAmendment | undefined = po?.amendments?.find((a) => a.amendmentNo === amendmentNo);
  const itemById = useMemo(() => new Map(items.map((i) => [i.id, i])), [items]);
  // Rounded per line, as the server does (Money.Line), so the totals shown are the totals saved.
  const lineTotals = lines.map((l) => lineMaths(Number(l.quantity) || 0, Number(l.rate) || 0, 0, Number(l.taxRate) || 0));
  const sub = lineTotals.reduce((s, t) => s + t.amount, 0);
  const tax = lineTotals.reduce((s, t) => s + t.tax, 0);

  const payload = (): UpsertCustomerPo => ({
    customerId: form.customerId, customerPoNo: form.customerPoNo.trim(), poDate: form.poDate || null,
    deliveryDate: form.deliveryDate || null, remarks: form.remarks.trim() || null,
    lines: lines.filter((l) => l.productId).map((l) => ({
      productId: l.productId, quantity: Number(l.quantity), rate: Number(l.rate), taxRate: l.taxRate === '' ? null : Number(l.taxRate),
      ...(amending && l.lineId ? { lineId: l.lineId } : {}),
    })),
    ...(isNew && fromQuotation ? { quotationId: fromQuotation.id } : {}),
    ...(amending ? { amendmentReason: reason.trim() } : {}),
  });

  async function save(e: FormEvent) {
    e.preventDefault();
    if (amending) {
      await act(`Amendment ${held ? amendmentNo : amendmentNo + 1} saved. It now waits for authorisation.`,
        () => api.updateCustomerPo(po!.id, payload()), fill);
      return;
    }
    const resubmit = po?.approvalStatus === 'Rejected';
    await act(resubmit ? 'Saved and sent for approval again.' : 'Saved. It now waits for authorisation.', () => (isNew ? api.createCustomerPo(payload()) : api.updateCustomerPo(po!.id, payload())), (saved) => {
      fill(saved);
      if (isNew) navigate(`${PO_ROUTE}/${saved.id}`, { replace: true });
    });
  }

  const setLine = (i: number, patch: Partial<LineForm>) => setLines(lines.map((l, j) => (j === i ? { ...l, ...patch } : l)));
  // A different item brings its own price and GST %; a rate typed before any item was chosen is kept.
  const pickItem = (i: number, productId: string) => {
    const it = itemById.get(productId);
    const keepTyped = !lines[i].productId;
    setLine(i, {
      productId,
      rate: keepTyped && lines[i].rate ? lines[i].rate : String(it?.unitPrice ?? ''),
      taxRate: keepTyped && lines[i].taxRate ? lines[i].taxRate : String(it?.taxRate ?? 0),
    });
  };
  // Each item once per P.O. (the server refuses repeats): the line using an item is named next to it in the other lists.
  const lineOfItem = new Map(lines.map((l, j) => [l.productId, j] as const).filter(([pid]) => pid));
  // Documents are raised only from a confirmed P.O. that isn't being (or waiting to be) amended.
  const open = po?.status === 'Confirmed' && !held && !amending;
  const canDecide = (po?.status === 'Draft' || held) && po?.approvalStatus === 'Pending' && !amending && can('authorisation', 'update');
  const startAmending = () => { setReason(held ? latest?.reason ?? '' : ''); setAmending(true); };
  const reload = () => api.customerPo(po!.id);
  const canProduce = open && can('work-orders', 'write');
  // A direct invoice dispatches as it bills, so it can only take what no delivery challan has dispatched.
  const canInvoice = open && can('sales-invoices', 'write') && po!.lines.some((l) => l.toDispatch > 0);
  const canDispatch = open && can('delivery-challans', 'write') && po!.lines.some((l) => l.toDispatch > 0);

  return (
    <>
      <p className="crumbs"><Link to={PO_ROUTE}>Customer P.O.</Link> › {isNew ? 'New' : po?.number ?? '…'}</p>
      <div className="page-head">
        <h1>
          {isNew ? 'New customer P.O.' : po?.number ?? 'Customer P.O.'}{' '}
          {po && <>{(po.status === 'Draft' || held) && <DocPill status={po.approvalStatus} />} <DocPill status={po.status} /></>}
          {amendmentNo > 0 && <span className="badge">Amendment {amendmentNo}</span>}
        </h1>
        {po && (
          <div className="row-actions">
            {canDecide && (
              <>
                <button disabled={busy} onClick={() => act(held
                  ? `Amendment ${amendmentNo} authorized. Work orders and invoices can be raised again.`
                  : 'Authorized and confirmed. Work orders and invoices can now be raised.',
                  () => api.approve(APPROVAL_TYPE, po.id).then(reload), fill)}>Authorize</button>
                <button className="link danger" disabled={busy} onClick={() => setRejecting('')}>Reject</button>
              </>
            )}
            {po.status === 'Draft' && can(PAGE, 'delete') && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Delete draft ${po.number}?`)
                && act('Deleted.', () => api.deleteCustomerPo(po.id), () => navigate(PO_ROUTE))}>Delete draft</button>
            )}
            {po.status === 'Confirmed' && !amending && can(PAGE, 'update') && (
              <button disabled={busy} onClick={startAmending}>Amend</button>
            )}
            {canDispatch && <Link className="button" to={`${DC_ROUTE}/new?poId=${po.id}`}>Dispatch</Link>}
            {open && can('proforma-invoices', 'write') && (
              <Link className="button" to={`${PROFORMA_ROUTE}/new?poId=${po.id}`}>Proforma invoice</Link>
            )}
            {canInvoice && <Link className="button" to={`${INVOICE_ROUTE}/new?poId=${po.id}`}>Create invoice</Link>}
            <Link className="button" to={`${PO_ROUTE}/${po.id}/print`}>Print</Link>
            {po.status === 'Confirmed' && !amending && can(PAGE, 'delete') && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Cancel ${po.number}?`)
                && act('Cancelled.', () => api.cancelCustomerPo(po.id), fill)}>Cancel P.O.</button>
            )}
          </div>
        )}
      </div>
      {(error || lookupError) && <p role="alert" className="error">{error ?? lookupError}</p>}
      {notice && <p role="status" className="ok">{notice}</p>}
      {po?.status === 'Draft' && po.approvalStatus === 'Pending' && !canDecide && (
        <p className="hint">Waiting for authorisation (Planning › Authorisation). Work orders and invoices can be raised once it is authorized.</p>
      )}
      {po?.status === 'Draft' && po.approvalStatus === 'Rejected' && (
        <p className="error" role="note">Rejected by {po.approvedBy ?? 'an approver'}: {po.approvalRemarks}. Change the P.O. and save it to send it again.</p>
      )}
      {po && po.status !== 'Draft' && po.approvalStatus === 'Authorized' && po.approvedBy && (
        <p className="hint">{amendmentNo > 0 ? `Amendment ${amendmentNo} authorized` : 'Authorized'} by {po.approvedBy}
          {po.approvedAt ? ` on ${fmtDate(po.approvedAt)}` : ''}.</p>
      )}
      {held && po.approvalStatus === 'Pending' && !canDecide && (
        <p className="hint">Amendment {amendmentNo} waits for authorisation (Planning › Authorisation). Nothing can be raised or submitted
          from this P.O. until it is authorized.</p>
      )}
      {held && po.approvalStatus === 'Rejected' && (
        <p className="error" role="note">Amendment {amendmentNo} was rejected by {po.approvedBy ?? 'an approver'}: {po.approvalRemarks}.
          Amend it again and save to send it back; nothing can be raised from the P.O. meanwhile.</p>
      )}
      {amending && (
        <p className="hint">Amending: lines with documents against them keep their item and can't be removed or go below what is
          already done; a new rate applies to future invoices only.</p>
      )}
      {rejecting !== null && po && (
        <form className="card form-grid" aria-label="Reject P.O." onSubmit={(e) => {
          e.preventDefault();
          void act('Rejected. The P.O. goes back to its author.', () => api.reject(APPROVAL_TYPE, po.id, rejecting.trim()).then(reload),
            (p) => { fill(p); setRejecting(null); });
        }}>
          <label className="span-all">Reason for rejecting<input required minLength={3} maxLength={500} value={rejecting}
            onChange={(e) => setRejecting(e.target.value)} /></label>
          <div className="actions">
            <button className="danger" disabled={busy}>Reject P.O.</button>
            <button type="button" className="link" onClick={() => setRejecting(null)}>Keep pending</button>
          </div>
        </form>
      )}

      {(fromQuotation || po?.quotationNumber) && (
        <p className="hint">From quotation{' '}
          {can('quotations', 'read')
            ? <Link to={`${QUOTATION_ROUTE}/${fromQuotation?.id ?? po!.quotationId}`}>{fromQuotation?.number ?? po!.quotationNumber}</Link>
            : fromQuotation?.number ?? po!.quotationNumber}
          {isNew && ': saving marks it Won.'}
        </p>
      )}
      <form className="card" onSubmit={save} aria-label="Customer P.O.">
        <fieldset disabled={!editable || busy} className="form-grid">
          <label>Customer
            <select aria-label="Customer" required disabled={amending} value={form.customerId}
              onChange={(e) => setForm({ ...form, customerId: e.target.value })}>
              <option value="">Choose…</option>
              {customers.map((c) => <option key={c.id} value={c.id}>{c.name}{c.city ? ` · ${c.city}` : ''}</option>)}
              {po && !customers.some((c) => c.id === po.customerId) && <option value={po.customerId}>{po.customerName}</option>}
            </select>
          </label>
          <label>Customer P.O. no.<input required maxLength={50} value={form.customerPoNo}
            onChange={(e) => setForm({ ...form, customerPoNo: e.target.value })} /></label>
          <label>P.O. date<input type="date" required max={today()} value={form.poDate} onChange={(e) => setForm({ ...form, poDate: e.target.value })} /></label>
          <label>Delivery date<input type="date" min={form.poDate} value={form.deliveryDate}
            onChange={(e) => setForm({ ...form, deliveryDate: e.target.value })} /></label>
        </fieldset>

        <div className="table-wrap">
          <table aria-label="Items" className="lines">
            <thead>
              <tr><th>#</th><th>Item</th><th className="num">Quantity</th><th className="num">Rate</th><th className="num">GST %</th>
                <th className="num">Amount</th>
                {po && po.status !== 'Draft' && <><th className="num">Produced</th><th className="num">Dispatched</th><th className="num">Invoiced</th>
                  <th className="num">In stock</th></>}
                {(editable || canProduce) && <th />}</tr>
            </thead>
            <tbody>
              {lines.map((l, i) => {
                const saved = po && po.status !== 'Draft' ? po.lines.find((x) => x.id === l.lineId) : undefined;
                const item = itemById.get(l.productId);
                const done = saved ? doneOn(saved) : 0;
                // On an amendment, a line with documents against it keeps its item and stays on the P.O.
                const locked = amending && !!saved && (!!saved.hasDocuments || done > 0);
                return (
                  <tr key={l.key}>
                    <td>{i + 1}</td>
                    <td>
                      {editable ? (
                        <select aria-label={`Item ${i + 1}`} required disabled={locked} value={l.productId} onChange={(e) => pickItem(i, e.target.value)}>
                          <option value="">Choose an item…</option>
                          {items.map((it) => {
                            const on = lineOfItem.get(it.id);
                            const taken = on !== undefined && on !== i;
                            return <option key={it.id} value={it.id} disabled={taken}>{it.sku} · {it.name}{taken ? ` (line ${on + 1})` : ''}</option>;
                          })}
                          {/* An item made inactive since the draft was saved: shown, so the server's "inactive" message makes sense. */}
                          {l.productId && !item && items.length > 0 && po?.lines.find((x) => x.productId === l.productId) && (() => {
                            const x = po.lines.find((y) => y.productId === l.productId)!;
                            return <option value={l.productId}>{x.sku} · {x.productName} (inactive)</option>;
                          })()}
                        </select>
                      ) : <>{saved?.sku ?? item?.sku} · {saved?.productName ?? item?.name}</>}
                      {item && editable && <div className="hint">In stock: {num.format(item.stockQuantity)} {item.uom ?? ''}</div>}
                    </td>
                    <td className="num">{editable ? <input aria-label={`Quantity ${i + 1}`} type="number" min={Math.max(1, amending ? done : 1)} step={1}
                      required value={l.quantity} onChange={(e) => setLine(i, { quantity: e.target.value })} /> : num.format(Number(l.quantity))}
                      {amending && done > 0 && <div className="hint">At least {num.format(done)} (done)</div>}</td>
                    <td className="num">{editable ? <input aria-label={`Rate ${i + 1}`} type="number" min={0} step="0.01" required value={l.rate}
                      onChange={(e) => setLine(i, { rate: e.target.value })} /> : inr.format(Number(l.rate))}</td>
                    <td className="num">{editable ? <input aria-label={`GST ${i + 1}`} type="number" min={0} max={100} step="0.01" value={l.taxRate}
                      onChange={(e) => setLine(i, { taxRate: e.target.value })} /> : l.taxRate}</td>
                    <td className="num">{inr.format(lineTotals[i].amount)}</td>
                    {po && po.status !== 'Draft' && (saved ? <>
                      <td className="num">{num.format(saved.producedQty)}</td>
                      <td className="num">{num.format(saved.dispatchedQty)}</td>
                      <td className="num">{num.format(saved.invoicedQty)}</td>
                      <td className="num">{num.format(saved.inStock)}</td>
                    </> : <><td /><td /><td /><td className="num">{item ? num.format(item.stockQuantity) : ''}</td></>)}
                    {editable && (
                      <td><button type="button" className="link danger" aria-label={`Remove line ${i + 1}`} disabled={lines.length === 1 || locked}
                        title={locked ? 'Documents have been raised against this line' : undefined}
                        onClick={() => setLines(lines.filter((_, j) => j !== i))}>Remove</button></td>
                    )}
                    {!editable && canProduce && (
                      <td>{saved && saved.toProduce > 0
                        ? <Link to={`${WO_ROUTE}/new?poId=${po!.id}&lineId=${saved.id}`} aria-label={`Produce line ${i + 1}`}>Produce {saved.toProduce}</Link>
                        : <span className="hint">Produced</span>}</td>
                    )}
                  </tr>
                );
              })}
            </tbody>
            <tfoot>
              <tr><td colSpan={5}>Sub-total</td><td className="num">{inr.format(po && !editable ? po.subTotal : sub)}</td></tr>
              <tr><td colSpan={5}>GST</td><td className="num">{inr.format(po && !editable ? po.taxTotal : tax)}</td></tr>
              <tr><td colSpan={5}>Total</td><td className="num">{inr.format(po && !editable ? po.grandTotal : sub + tax)}</td></tr>
            </tfoot>
          </table>
        </div>
        {editable && <button type="button" className="link" onClick={() => setLines([...lines, emptyLine()])}>+ Add item</button>}

        <fieldset disabled={!editable || busy} className="form-grid">
          <label className="span-all">Remarks<input maxLength={500} value={form.remarks} onChange={(e) => setForm({ ...form, remarks: e.target.value })} /></label>
        </fieldset>
        {amending && (
          <fieldset disabled={busy} className="form-grid">
            <label className="span-all">Reason for amendment<input required maxLength={500} value={reason}
              placeholder="e.g. Customer's revised P.O. dated …" onChange={(e) => setReason(e.target.value)} /></label>
          </fieldset>
        )}
        {editable && !amending && (
          <div className="actions">
            <button disabled={busy}>{busy ? 'Saving…' : 'Save draft'}</button>
            <span className="hint">Once authorized it is confirmed, and production and invoicing can start.</span>
          </div>
        )}
        {amending && (
          <div className="actions">
            <button disabled={busy}>{busy ? 'Saving…' : 'Save amendment'}</button>
            <button type="button" className="link" disabled={busy} onClick={() => fill(po!)}>Discard changes</button>
            <span className="hint">It goes to Planning › Authorisation; until it is authorized nothing can be raised from this P.O.</span>
          </div>
        )}
      </form>

      {po?.amendments && po.amendments.length > 0 && <Amendments amendments={po.amendments} />}

      {po && (po.status === 'Confirmed' || po.contractReview) && (
        <ChecklistEditor kind="Contract Review" title="Contract review" answers={po.contractReview?.answers ?? []}
          editable={po.status === 'Confirmed' && can(PAGE, 'update')} results={REVIEW_RESULTS} remarksFor={['Accepted with Deviations', 'Not Accepted']}
          result={po.contractReview?.result ?? null} remarks={po.contractReview?.remarks ?? null} busy={busy} submitLabel="Record contract review"
          onSubmit={(result, remarks, answers) => void act(
            result === 'Not Accepted' ? 'Recorded: not accepted. Take it up with the customer.' : 'Contract review recorded. Do the risk analysis next.',
            () => api.recordContractReview(po.id, result as ContractReviewResult, remarks, answers), fill)} />
      )}
      {po?.contractReview?.by && (
        <p className="hint">Contract review by {po.contractReview.by}{po.contractReview.at ? ` on ${fmtDate(po.contractReview.at)}` : ''}
          {po.contractReview.remarks ? `: ${po.contractReview.remarks}` : '.'}</p>
      )}
      {po && (po.riskAnalysis || (po.status === 'Confirmed' && po.contractReview && po.contractReview.result !== 'Not Accepted')) && (
        <ChecklistEditor kind="Risk Analysis" title="Risk analysis" answers={po.riskAnalysis?.answers ?? []}
          editable={po.status === 'Confirmed' && can(PAGE, 'update')} results={RISK_LEVELS} remarksFor={['High']}
          result={po.riskAnalysis?.result ?? null} remarks={po.riskAnalysis?.remarks ?? null} busy={busy} submitLabel="Record risk analysis"
          onSubmit={(result, remarks, answers) => void act('Risk analysis recorded.',
            () => api.recordRiskAnalysis(po.id, result as RiskLevel, remarks, answers), fill)} />
      )}
      {po?.riskAnalysis?.by && (
        <p className="hint">Risk analysis by {po.riskAnalysis.by}{po.riskAnalysis.at ? ` on ${fmtDate(po.riskAnalysis.at)}` : ''}
          {po.riskAnalysis.remarks ? `: ${po.riskAnalysis.remarks}` : '.'}</p>
      )}

      {po && po.status !== 'Draft' && (
        <section className="card" aria-label="Linked documents">
          <h2>Work orders</h2>
          {po.workOrders.length === 0 ? <p className="hint">None yet.</p> : (
            <ul className="doc-links">{po.workOrders.map((w) => (
              <li key={w.id}><Link to={`${WO_ROUTE}/${w.id}`}>{w.number}</Link> {w.detail} · {fmtDate(w.date)} <DocPill status={w.status} /></li>
            ))}</ul>
          )}
          <h2>Delivery challans</h2>
          {(po.deliveryChallans ?? []).length === 0 ? <p className="hint">None yet.</p> : (
            <ul className="doc-links">{po.deliveryChallans!.map((d) => (
              <li key={d.id}><Link to={`${DC_ROUTE}/${d.id}`}>{d.number}</Link> {d.detail} · {fmtDate(d.date)} <DocPill status={d.status} /></li>
            ))}</ul>
          )}
          {(po.proformaInvoices ?? []).length > 0 && (
            <>
              <h2>Proforma invoices</h2>
              <ul className="doc-links">{po.proformaInvoices!.map((x) => (
                <li key={x.id}><Link to={`${PROFORMA_ROUTE}/${x.id}`}>{x.number}</Link> {inr.format(x.amount)} · {fmtDate(x.date)}{' '}
                  <DocPill status={x.status} label={x.status === 'Submitted' ? 'Issued' : undefined} /></li>
              ))}</ul>
            </>
          )}
          <h2>Invoices</h2>
          {po.invoices.length === 0 ? <p className="hint">None yet.</p> : (
            <ul className="doc-links">{po.invoices.map((inv) => (
              <li key={inv.id}><Link to={`${INVOICE_ROUTE}/${inv.id}`}>{inv.number}</Link> {inr.format(inv.amount)} · {fmtDate(inv.date)} <DocPill status={inv.status} /></li>
            ))}</ul>
          )}
        </section>
      )}
    </>
  );
}

/** What one amendment changed: header fields, and lines added, removed or changed (matched by item, which is on a P.O. once). */
export function amendmentChanges(a: CustomerPoAmendment): string[] {
  const { before: b, after: n } = a;
  const out: string[] = [];
  if (b.customerPoNo !== n.customerPoNo) out.push(`Customer P.O. no. ${b.customerPoNo} → ${n.customerPoNo}`);
  if (b.poDate !== n.poDate) out.push(`P.O. date ${fmtDate(b.poDate)} → ${fmtDate(n.poDate)}`);
  if (b.deliveryDate !== n.deliveryDate) out.push(`Delivery date ${b.deliveryDate ? fmtDate(b.deliveryDate) : '—'} → ${n.deliveryDate ? fmtDate(n.deliveryDate) : '—'}`);
  if ((b.remarks ?? '') !== (n.remarks ?? '')) out.push('Remarks changed');
  for (const was of b.lines) {
    const now = n.lines.find((l) => l.productId === was.productId);
    if (!now) out.push(`Line ${was.lineNo} removed: ${was.sku} × ${num.format(was.quantity)}`);
    else {
      const parts: string[] = [];
      if (was.quantity !== now.quantity) parts.push(`qty ${num.format(was.quantity)} → ${num.format(now.quantity)}`);
      if (was.rate !== now.rate) parts.push(`rate ${inr.format(was.rate)} → ${inr.format(now.rate)}`);
      if (was.taxRate !== now.taxRate) parts.push(`GST ${was.taxRate}% → ${now.taxRate}%`);
      if (parts.length) out.push(`Line ${now.lineNo} (${now.sku}): ${parts.join(', ')}`);
    }
  }
  for (const now of n.lines.filter((l) => !b.lines.some((x) => x.productId === l.productId)))
    out.push(`Line ${now.lineNo} added: ${now.sku} × ${num.format(now.quantity)} @ ${inr.format(now.rate)}`);
  if (b.grandTotal !== n.grandTotal) out.push(`Total ${inr.format(b.grandTotal)} → ${inr.format(n.grandTotal)}`);
  return out;
}

/** Every amendment of a confirmed P.O., newest first, with what it changed and the decision. */
function Amendments({ amendments }: { amendments: CustomerPoAmendment[] }) {
  return (
    <section className="card" aria-label="Amendments">
      <h2>Amendments</h2>
      <ul className="doc-links">
        {[...amendments].reverse().map((a) => (
          <li key={a.id}>
            <strong>Amendment {a.amendmentNo}</strong> · {fmtDate(a.createdAt)}{a.createdBy ? ` by ${a.createdBy}` : ''}{' '}
            <DocPill status={a.status} />
            <div>Reason: {a.reason}</div>
            {a.status !== 'Pending' && a.decidedBy && (
              <div className="hint">{a.status} by {a.decidedBy}{a.decidedAt ? ` on ${fmtDate(a.decidedAt)}` : ''}
                {a.decisionRemarks ? `: ${a.decisionRemarks}` : ''}</div>
            )}
            <ul>{amendmentChanges(a).map((c) => <li key={c}>{c}</li>)}</ul>
          </li>
        ))}
      </ul>
    </section>
  );
}
