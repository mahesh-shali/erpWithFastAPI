import { useCallback, useEffect, useMemo, useRef, useState, type FormEvent } from 'react';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import { api, type Enquiry, type PagedResult, type Quotation, type QuotationSummary, type UpsertQuotation } from '../../api/client';
import { TermList, termListId } from '../../components/MasterSuggestions';
import { usePermissions } from '../../auth/PermissionsContext';
import { errorText, fmtDate, inr, num, today } from '../inventory/format';
import { DocPill, ENQUIRY_ROUTE, PO_ROUTE, Pager, QUOTATION_ROUTE, useDocAction, useSalesLookups } from './shared';

const PAGE = 'quotations';
const APPROVAL_TYPE = 'quotation';

/** Sales & Labour Work › Orders › Quotations: prices offered to customers. */
export function QuotationsPage() {
  const { can } = usePermissions();
  const [f, setF] = useState({ status: '', approval: '', search: '', page: 1 });
  const [search, setSearch] = useState('');
  const [data, setData] = useState<PagedResult<QuotationSummary> | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => { const t = setTimeout(() => setF((x) => (x.search === search ? x : { ...x, search, page: 1 })), 300); return () => clearTimeout(t); }, [search]);
  useEffect(() => {
    let alive = true;
    api.quotations(f).then((d) => alive && setData(d)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [f]);

  return (
    <>
      <div className="page-head">
        <h1>Quotations</h1>
        {can(PAGE, 'write') && <Link className="button" to={`${QUOTATION_ROUTE}/new`}>New quotation</Link>}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      <div className="card toolbar">
        <label>Status
          <select aria-label="Status" value={f.status} onChange={(e) => setF({ ...f, status: e.target.value, page: 1 })}>
            <option value="">All</option><option>Open</option><option>Won</option><option>Lost</option>
          </select>
        </label>
        <label>Approval
          <select aria-label="Approval" value={f.approval} onChange={(e) => setF({ ...f, approval: e.target.value, page: 1 })}>
            <option value="">All</option><option>Pending</option><option>Authorized</option><option>Rejected</option>
          </select>
        </label>
        <label className="grow">Search<input type="search" placeholder="Quotation number, customer or enquiry ref." value={search}
          onChange={(e) => setSearch(e.target.value)} /></label>
      </div>
      <div className="card table-wrap">
        <table aria-label="Quotations">
          <thead>
            <tr><th>Number</th><th>Date</th><th>Customer</th><th>Enquiry ref.</th><th>Valid until</th>
              <th className="num">Total</th><th>Approval</th><th>Status</th></tr>
          </thead>
          <tbody>
            {data?.items.map((q) => (
              <tr key={q.id}>
                <td><Link to={`${QUOTATION_ROUTE}/${q.id}`}>{q.number}</Link></td>
                <td>{fmtDate(q.quoteDate)}</td><td>{q.customerName}</td><td>{q.enquiryRef ?? '—'}</td>
                <td>{q.validUntil ? fmtDate(q.validUntil) : '—'}{q.isExpired && <> <span className="tag">Expired</span></>}</td>
                <td className="num">{inr.format(q.grandTotal)}</td>
                <td><DocPill status={q.approvalStatus} /></td><td><DocPill status={q.status} /></td>
              </tr>
            ))}
          </tbody>
        </table>
        {data && data.items.length === 0 && <p className="hint">No quotations found.</p>}
        {data && <Pager page={f.page} total={data.total} pageSize={data.pageSize} onPage={(page) => setF({ ...f, page })} />}
      </div>
    </>
  );
}

interface LineForm { productId: string; quantity: string; rate: string; taxRate: string }
const emptyLine = (): LineForm => ({ productId: '', quantity: '1', rate: '', taxRate: '' });
const r2 = (v: number) => Math.round(v * 100) / 100;

/**
 * /sales/quotations/new[?enquiryId=] and /:id: edit until authorized (saving sends it for approval), authorize / reject here
 * with the right, then make a Customer P.O. from it (Won) or mark it Lost. Made from a feasible enquiry, it starts with the
 * enquiry's customer and items (rate = their target rate, else the item's price) and marks the enquiry Quoted.
 */
export function QuotationPage() {
  const { id } = useParams();
  const [params] = useSearchParams();
  const enquiryId = params.get('enquiryId');
  const isNew = !id || id === 'new';
  const navigate = useNavigate();
  const { can } = usePermissions();
  const [q, setQ] = useState<Quotation | null>(null);
  const [form, setForm] = useState({ customerId: '', quoteDate: today(), validUntil: '', enquiryRef: '', paymentTerms: '', deliveryTerms: '', remarks: '' });
  const [lines, setLines] = useState<LineForm[]>([emptyLine()]);
  const [rejecting, setRejecting] = useState<string | null>(null);
  const [losing, setLosing] = useState<string | null>(null);
  const { busy, error, setError, notice, act } = useDocAction();
  const [enquiry, setEnquiry] = useState<Enquiry | null>(null);
  const prefilled = useRef(false);

  const open = isNew || q?.status === 'Open';
  const editable = isNew ? can(PAGE, 'write') : !!q && open && q.approvalStatus !== 'Authorized' && can(PAGE, 'update');
  const { customers, items, lookupError } = useSalesLookups({ customers: editable, items: editable });
  const itemById = useMemo(() => new Map(items.map((i) => [i.id, i])), [items]);
  const fromEnquiry = isNew && !!enquiryId;

  useEffect(() => { if (fromEnquiry) api.enquiry(enquiryId!).then(setEnquiry).catch((e) => setError(errorText(e))); }, [fromEnquiry, enquiryId, setError]);
  // Once the enquiry and the item list are in, start from what the customer asked for (once: the user may change it after).
  useEffect(() => {
    if (!enquiry || items.length === 0 || prefilled.current) return;
    prefilled.current = true;
    setForm((f) => ({ ...f, customerId: enquiry.customerId, enquiryRef: enquiry.customerRef ?? enquiry.number }));
    const fromLines = enquiry.lines.filter((l) => l.productId).map((l) => {
      const it = itemById.get(l.productId!);
      return { productId: l.productId!, quantity: String(l.quantity), rate: String(l.targetRate ?? it?.unitPrice ?? ''), taxRate: String(it?.taxRate ?? 0) };
    });
    if (fromLines.length) setLines(fromLines);
  }, [enquiry, items, itemById]);
  const described = enquiry?.lines.filter((l) => !l.productId) ?? [];

  const fill = useCallback((x: Quotation) => {
    setQ(x);
    setForm({ customerId: x.customerId, quoteDate: x.quoteDate, validUntil: x.validUntil ?? '', enquiryRef: x.enquiryRef ?? '',
      paymentTerms: x.paymentTerms ?? '', deliveryTerms: x.deliveryTerms ?? '', remarks: x.remarks ?? '' });
    setLines(x.lines.map((l) => ({ productId: l.productId, quantity: String(l.quantity), rate: String(l.rate), taxRate: String(l.taxRate) })));
  }, []);
  useEffect(() => { if (!isNew) api.quotation(id!).then(fill).catch((e) => setError(errorText(e))); }, [id, isNew, fill, setError]);
  const reload = () => api.quotation(q!.id);

  const totals = lines.map((l) => {
    const amount = r2((Number(l.quantity) || 0) * (Number(l.rate) || 0));
    return { amount, tax: r2(amount * (Number(l.taxRate) || 0) / 100) };
  });
  const sub = totals.reduce((s, t) => s + t.amount, 0);
  const tax = totals.reduce((s, t) => s + t.tax, 0);

  const payload = (): UpsertQuotation => ({
    customerId: form.customerId, quoteDate: form.quoteDate || null, validUntil: form.validUntil || null,
    enquiryRef: form.enquiryRef.trim() || null, paymentTerms: form.paymentTerms.trim() || null, deliveryTerms: form.deliveryTerms.trim() || null,
    remarks: form.remarks.trim() || null,
    lines: lines.filter((l) => l.productId).map((l) => ({
      productId: l.productId, quantity: Number(l.quantity), rate: Number(l.rate), taxRate: l.taxRate === '' ? null : Number(l.taxRate),
    })),
    enquiryId: isNew ? enquiryId : q?.enquiryId ?? null,
  });

  async function save(e: FormEvent) {
    e.preventDefault();
    const resubmit = q?.approvalStatus === 'Rejected';
    await act(resubmit ? 'Saved and sent for approval again.' : 'Saved. It now waits for authorisation.',
      () => (isNew ? api.createQuotation(payload()) : api.updateQuotation(q!.id, payload())), (saved) => {
        fill(saved);
        if (isNew) navigate(`${QUOTATION_ROUTE}/${saved.id}`, { replace: true });
      });
  }
  const setLine = (i: number, patch: Partial<LineForm>) => setLines(lines.map((l, j) => (j === i ? { ...l, ...patch } : l)));
  const pickItem = (i: number, productId: string) => {
    const it = itemById.get(productId);
    setLine(i, { productId, rate: lines[i].rate || String(it?.unitPrice ?? ''), taxRate: lines[i].taxRate || String(it?.taxRate ?? 0) });
  };
  const canDecide = !!q && q.status === 'Open' && q.approvalStatus === 'Pending' && can('authorisation', 'update');
  const canWin = !!q && q.status === 'Open' && q.approvalStatus === 'Authorized' && can('customer-pos', 'write');

  return (
    <>
      <p className="crumbs"><Link to={QUOTATION_ROUTE}>Quotations</Link> › {isNew ? 'New' : q?.number ?? '…'}</p>
      <div className="page-head">
        <h1>
          {isNew ? 'New quotation' : q?.number ?? 'Quotation'}{' '}
          {q && <>{q.status === 'Open' && <DocPill status={q.approvalStatus} />} <DocPill status={q.status} /></>}
          {q?.isExpired && <> <span className="tag">Expired</span></>}
        </h1>
        {q && (
          <div className="row-actions">
            {canDecide && (
              <>
                <button disabled={busy} onClick={() => act('Authorized. It can be sent and turned into a customer P.O.',
                  () => api.approve(APPROVAL_TYPE, q.id).then(reload), fill)}>Authorize</button>
                <button className="link danger" disabled={busy} onClick={() => setRejecting('')}>Reject</button>
              </>
            )}
            {canWin && <Link className="button" to={`${PO_ROUTE}/new?quotationId=${q.id}`}>Make customer P.O.</Link>}
            {q.status === 'Open' && can(PAGE, 'update') && (
              <button className="link danger" disabled={busy} onClick={() => setLosing('')}>Mark lost</button>
            )}
            {editable && can(PAGE, 'delete') && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Delete ${q.number}?`)
                && act('Deleted.', () => api.deleteQuotation(q.id), () => navigate(QUOTATION_ROUTE))}>Delete</button>
            )}
          </div>
        )}
      </div>
      {(error || lookupError) && <p role="alert" className="error">{error ?? lookupError}</p>}
      {notice && <p role="status" className="ok">{notice}</p>}
      {q?.status === 'Open' && q.approvalStatus === 'Pending' && !canDecide && (
        <p className="hint">Waiting for authorisation (Planning › Authorisation).</p>
      )}
      {q?.status === 'Open' && q.approvalStatus === 'Rejected' && (
        <p className="error" role="note">Rejected by {q.approvedBy ?? 'an approver'}: {q.approvalRemarks}. Change the quotation and save it to send it again.</p>
      )}
      {q?.approvalStatus === 'Authorized' && q.approvedBy && (
        <p className="hint">Authorized by {q.approvedBy}{q.approvedAt ? ` on ${fmtDate(q.approvedAt)}` : ''}.</p>
      )}
      {q?.status === 'Lost' && <p className="error" role="note">Lost: {q.lostReason}</p>}
      {(enquiry || q?.enquiryNumber) && (
        <p className="hint">From enquiry {can('enquiries', 'read')
          ? <Link to={`${ENQUIRY_ROUTE}/${enquiry?.id ?? q!.enquiryId}`}>{enquiry?.number ?? q!.enquiryNumber}</Link>
          : enquiry?.number ?? q!.enquiryNumber}</p>
      )}
      {described.length > 0 && (
        <p className="hint" role="note">The enquiry also asks for items not in the master ({described.map((l) => l.description).join('; ')}):
          add them to Items, then to this quotation.</p>
      )}
      {rejecting !== null && q && (
        <form className="card form-grid" aria-label="Reject quotation" onSubmit={(e) => {
          e.preventDefault();
          void act('Rejected. The quotation goes back to its author.', () => api.reject(APPROVAL_TYPE, q.id, rejecting.trim()).then(reload),
            (x) => { fill(x); setRejecting(null); });
        }}>
          <label className="span-all">Reason for rejecting<input required minLength={3} maxLength={500} value={rejecting}
            onChange={(e) => setRejecting(e.target.value)} /></label>
          <div className="actions">
            <button className="danger" disabled={busy}>Reject quotation</button>
            <button type="button" className="link" onClick={() => setRejecting(null)}>Keep pending</button>
          </div>
        </form>
      )}
      {losing !== null && q && (
        <form className="card form-grid" aria-label="Mark quotation lost" onSubmit={(e) => {
          e.preventDefault();
          void act('Marked lost.', () => api.markQuotationLost(q.id, losing.trim()), (x) => { fill(x); setLosing(null); });
        }}>
          <label className="span-all">Why was it lost?<input required minLength={3} maxLength={500} value={losing}
            onChange={(e) => setLosing(e.target.value)} /></label>
          <div className="actions">
            <button className="danger" disabled={busy}>Mark lost</button>
            <button type="button" className="link" onClick={() => setLosing(null)}>Keep open</button>
          </div>
        </form>
      )}

      <form className="card" onSubmit={save} aria-label="Quotation">
        <fieldset disabled={!editable || busy} className="form-grid">
          <label>Customer
            {editable ? (
              <select aria-label="Customer" required value={form.customerId} disabled={fromEnquiry || !!q?.enquiryId}
                onChange={(e) => setForm({ ...form, customerId: e.target.value })}>
                <option value="">Choose…</option>
                {customers.map((c) => <option key={c.id} value={c.id}>{c.name}{c.city ? ` · ${c.city}` : ''}</option>)}
                {q && !customers.some((c) => c.id === q.customerId) && <option value={q.customerId}>{q.customerName}</option>}
              </select>
            ) : <span>{q?.customerName ?? '—'}</span>}
          </label>
          <label>Quotation date<input type="date" required max={today()} value={form.quoteDate} onChange={(e) => setForm({ ...form, quoteDate: e.target.value })} /></label>
          <label>Valid until<input type="date" min={form.quoteDate} value={form.validUntil} onChange={(e) => setForm({ ...form, validUntil: e.target.value })} /></label>
          <label>Enquiry ref.<input maxLength={50} value={form.enquiryRef} onChange={(e) => setForm({ ...form, enquiryRef: e.target.value })} /></label>
          <label>Payment terms<input maxLength={200} list={termListId('Payment')} value={form.paymentTerms}
            onChange={(e) => setForm({ ...form, paymentTerms: e.target.value })} /><TermList kind="Payment" /></label>
          <label>Delivery terms<input maxLength={200} list={termListId('Delivery')} value={form.deliveryTerms}
            onChange={(e) => setForm({ ...form, deliveryTerms: e.target.value })} /><TermList kind="Delivery" /></label>
        </fieldset>

        <div className="table-wrap">
          <table aria-label="Items" className="lines">
            <thead>
              <tr><th>#</th><th>Item</th><th className="num">Quantity</th><th className="num">Rate</th><th className="num">GST %</th>
                <th className="num">Amount</th>{editable && <th />}</tr>
            </thead>
            <tbody>
              {lines.map((l, i) => {
                const saved = q?.lines[i];
                return (
                  <tr key={i}>
                    <td>{i + 1}</td>
                    <td>{editable ? (
                      <select aria-label={`Item ${i + 1}`} required value={l.productId} onChange={(e) => pickItem(i, e.target.value)}>
                        <option value="">Choose an item…</option>
                        {items.map((it) => <option key={it.id} value={it.id}>{it.sku} · {it.name}</option>)}
                      </select>
                    ) : <>{saved?.sku} · {saved?.productName}</>}</td>
                    <td className="num">{editable ? <input aria-label={`Quantity ${i + 1}`} type="number" min={1} step={1} required value={l.quantity}
                      onChange={(e) => setLine(i, { quantity: e.target.value })} /> : `${num.format(Number(l.quantity))} ${saved?.uom ?? ''}`}</td>
                    <td className="num">{editable ? <input aria-label={`Rate ${i + 1}`} type="number" min={0} step="0.01" required value={l.rate}
                      onChange={(e) => setLine(i, { rate: e.target.value })} /> : inr.format(Number(l.rate))}</td>
                    <td className="num">{editable ? <input aria-label={`GST ${i + 1}`} type="number" min={0} max={100} step="0.01" value={l.taxRate}
                      onChange={(e) => setLine(i, { taxRate: e.target.value })} /> : l.taxRate}</td>
                    <td className="num">{inr.format(totals[i].amount)}</td>
                    {editable && (
                      <td><button type="button" className="link danger" aria-label={`Remove line ${i + 1}`} disabled={lines.length === 1}
                        onClick={() => setLines(lines.filter((_, j) => j !== i))}>Remove</button></td>
                    )}
                  </tr>
                );
              })}
            </tbody>
            <tfoot>
              <tr><td colSpan={5}>Sub-total</td><td className="num">{inr.format(q && !editable ? q.subTotal : sub)}</td></tr>
              <tr><td colSpan={5}>GST</td><td className="num">{inr.format(q && !editable ? q.taxTotal : tax)}</td></tr>
              <tr><td colSpan={5}>Total</td><td className="num">{inr.format(q && !editable ? q.grandTotal : sub + tax)}</td></tr>
            </tfoot>
          </table>
        </div>
        {editable && <button type="button" className="link" onClick={() => setLines([...lines, emptyLine()])}>+ Add item</button>}

        <fieldset disabled={!editable || busy} className="form-grid">
          <label className="span-all">Remarks<input maxLength={500} value={form.remarks} onChange={(e) => setForm({ ...form, remarks: e.target.value })} /></label>
        </fieldset>
        {editable && (
          <div className="actions">
            <button disabled={busy || !form.customerId}>{busy ? 'Saving…' : 'Save'}</button>
            <span className="hint">Saving sends it for authorisation; it can be changed until it is authorized.</span>
          </div>
        )}
      </form>

      {q && q.customerPos.length > 0 && (
        <section className="card" aria-label="Customer P.O.s">
          <h2>Customer P.O.s</h2>
          <ul className="doc-links">{q.customerPos.map((p) => (
            <li key={p.id}>{can('customer-pos', 'read') ? <Link to={`${PO_ROUTE}/${p.id}`}>{p.number}</Link> : p.number} {p.detail} ·{' '}
              {inr.format(p.amount)} <DocPill status={p.status} /></li>
          ))}</ul>
        </section>
      )}
    </>
  );
}
