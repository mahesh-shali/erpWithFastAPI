import { useCallback, useEffect, useMemo, useState, type FormEvent } from 'react';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import { api, type Enquiry, type EnquirySummary, type Feasibility, type PagedResult, type UpsertEnquiry } from '../../api/client';
import { usePermissions } from '../../auth/PermissionsContext';
import { errorText, fmtDate, inr, num, today } from '../inventory/format';
import { ChecklistEditor } from './ChecklistEditor';
import { DocPill, ENQUIRY_ROUTE, LEAD_ROUTE, Pager, QUOTATION_ROUTE, useDocAction, useSalesLookups } from './shared';

const PAGE = 'enquiries';
const RESULTS = ['Feasible', 'Not Feasible'];

/** Sales & Labour Work › Orders › Customer Enquiries. */
export function EnquiriesPage() {
  const { can } = usePermissions();
  const [f, setF] = useState({ status: '', feasibility: '', search: '', page: 1 });
  const [search, setSearch] = useState('');
  const [data, setData] = useState<PagedResult<EnquirySummary> | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => { const t = setTimeout(() => setF((x) => (x.search === search ? x : { ...x, search, page: 1 })), 300); return () => clearTimeout(t); }, [search]);
  useEffect(() => {
    let alive = true;
    api.enquiries(f).then((d) => alive && setData(d)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [f]);

  return (
    <>
      <div className="page-head">
        <h1>Customer enquiries</h1>
        {can(PAGE, 'write') && <Link className="button" to={`${ENQUIRY_ROUTE}/new`}>New enquiry</Link>}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      <div className="card toolbar">
        <label>Status
          <select aria-label="Status" value={f.status} onChange={(e) => setF({ ...f, status: e.target.value, page: 1 })}>
            <option value="">All</option><option>Open</option><option>Quoted</option><option>Regretted</option>
          </select>
        </label>
        <label>Feasibility
          <select aria-label="Feasibility" value={f.feasibility} onChange={(e) => setF({ ...f, feasibility: e.target.value, page: 1 })}>
            <option value="">All</option><option>Pending</option><option>Feasible</option><option>Not Feasible</option>
          </select>
        </label>
        <label className="grow">Search<input type="search" placeholder="Enquiry number, customer or their reference" value={search}
          onChange={(e) => setSearch(e.target.value)} /></label>
      </div>
      <div className="card table-wrap">
        <table aria-label="Customer enquiries">
          <thead>
            <tr><th>Number</th><th>Date</th><th>Customer</th><th>Their ref.</th><th>Required by</th><th className="num">Items</th>
              <th>Feasibility</th><th>Status</th></tr>
          </thead>
          <tbody>
            {data?.items.map((e) => (
              <tr key={e.id}>
                <td><Link to={`${ENQUIRY_ROUTE}/${e.id}`}>{e.number}</Link></td>
                <td>{fmtDate(e.enquiryDate)}</td><td>{e.customerName}</td><td>{e.customerRef ?? '—'}</td>
                <td>{e.requiredBy ? fmtDate(e.requiredBy) : '—'}</td><td className="num">{e.lineCount}</td>
                <td><DocPill status={e.feasibility} /></td><td><DocPill status={e.status} /></td>
              </tr>
            ))}
          </tbody>
        </table>
        {data && data.items.length === 0 && <p className="hint">No enquiries found.</p>}
        {data && <Pager page={f.page} total={data.total} pageSize={data.pageSize} onPage={(page) => setF({ ...f, page })} />}
      </div>
    </>
  );
}

interface LineForm { productId: string; description: string; quantity: string; targetRate: string }
const emptyLine = (): LineForm => ({ productId: '', description: '', quantity: '1', targetRate: '' });

/**
 * /sales/enquiries/new[?customerId=&leadId=] and /:id: what the customer asks for (items from the master or described),
 * the feasibility study, then "Make quotation" once it is feasible; or Regret.
 */
export function EnquiryPage() {
  const { id } = useParams();
  const [params] = useSearchParams();
  const isNew = !id || id === 'new';
  const navigate = useNavigate();
  const { can } = usePermissions();
  const [enq, setEnq] = useState<Enquiry | null>(null);
  const [form, setForm] = useState({
    customerId: params.get('customerId') ?? '', leadId: params.get('leadId') ?? '', enquiryDate: today(), customerRef: '', requiredBy: '', remarks: '',
  });
  const [lines, setLines] = useState<LineForm[]>([emptyLine()]);
  const [regretting, setRegretting] = useState<string | null>(null);
  const { busy, error, setError, notice, act } = useDocAction();

  const open = isNew || enq?.status === 'Open';
  const editable = isNew ? can(PAGE, 'write') : open && can(PAGE, 'update');
  const { customers, items, lookupError } = useSalesLookups({ customers: editable, items: editable });
  const itemById = useMemo(() => new Map(items.map((i) => [i.id, i])), [items]);

  const fill = useCallback((e: Enquiry) => {
    setEnq(e);
    setForm({ customerId: e.customerId, leadId: e.leadId ?? '', enquiryDate: e.enquiryDate, customerRef: e.customerRef ?? '',
      requiredBy: e.requiredBy ?? '', remarks: e.remarks ?? '' });
    setLines(e.lines.map((l) => ({ productId: l.productId ?? '', description: l.description ?? '', quantity: String(l.quantity),
      targetRate: l.targetRate == null ? '' : String(l.targetRate) })));
  }, []);
  useEffect(() => { if (!isNew) api.enquiry(id!).then(fill).catch((e) => setError(errorText(e))); }, [id, isNew, fill, setError]);

  const payload = (): UpsertEnquiry => ({
    customerId: form.customerId, leadId: form.leadId || null, enquiryDate: form.enquiryDate || null, customerRef: form.customerRef.trim() || null,
    requiredBy: form.requiredBy || null, remarks: form.remarks.trim() || null,
    lines: lines.filter((l) => l.productId || l.description.trim()).map((l) => ({
      productId: l.productId || null, description: l.description.trim() || null, quantity: Number(l.quantity),
      targetRate: l.targetRate === '' ? null : Number(l.targetRate),
    })),
  });

  async function save(e: FormEvent) {
    e.preventDefault();
    if (payload().lines.length === 0) { setError('Choose or describe at least one item.'); return; }
    const restudy = enq?.feasibility !== 'Pending' && !isNew;
    await act(restudy ? 'Saved. If what is asked changed, the feasibility study has to be recorded again.' : 'Saved.',
      () => (isNew ? api.createEnquiry(payload()) : api.updateEnquiry(enq!.id, payload())), (saved) => {
        fill(saved);
        if (isNew) navigate(`${ENQUIRY_ROUTE}/${saved.id}`, { replace: true });
      });
  }
  const setLine = (i: number, patch: Partial<LineForm>) => setLines(lines.map((l, j) => (j === i ? { ...l, ...patch } : l)));
  const canQuote = !!enq && enq.status === 'Open' && enq.feasibility === 'Feasible' && can('quotations', 'write');

  return (
    <>
      <p className="crumbs"><Link to={ENQUIRY_ROUTE}>Customer enquiries</Link> › {isNew ? 'New' : enq?.number ?? '…'}</p>
      <div className="page-head">
        <h1>
          {isNew ? 'New enquiry' : enq?.number ?? 'Enquiry'}{' '}
          {enq && <>{enq.status === 'Open' && <DocPill status={enq.feasibility} />} <DocPill status={enq.status} /></>}
        </h1>
        {enq && (
          <div className="row-actions">
            {canQuote && <Link className="button" to={`${QUOTATION_ROUTE}/new?enquiryId=${enq.id}`}>Make quotation</Link>}
            {enq.status === 'Open' && can(PAGE, 'update') && (
              <button className="link danger" disabled={busy} onClick={() => setRegretting('')}>Regret</button>
            )}
            {enq.status === 'Open' && enq.quotations.length === 0 && can(PAGE, 'delete') && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Delete ${enq.number}?`)
                && act('Deleted.', () => api.deleteEnquiry(enq.id), () => navigate(ENQUIRY_ROUTE))}>Delete</button>
            )}
          </div>
        )}
      </div>
      {(error || lookupError) && <p role="alert" className="error">{error ?? lookupError}</p>}
      {notice && <p role="status" className="ok">{notice}</p>}
      {enq?.status === 'Open' && enq.feasibility === 'Pending' && (
        <p className="hint">Record the feasibility study below; a quotation can be made once the enquiry is found feasible.</p>
      )}
      {enq?.status === 'Regretted' && <p className="error" role="note">Regretted: {enq.regretReason}</p>}
      {enq?.leadNumber && (
        <p className="hint">From lead {can('leads', 'read') ? <Link to={`${LEAD_ROUTE}/${enq.leadId}`}>{enq.leadNumber}</Link> : enq.leadNumber}</p>
      )}
      {regretting !== null && enq && (
        <form className="card form-grid" aria-label="Regret enquiry" onSubmit={(e) => {
          e.preventDefault();
          void act('Regretted.', () => api.regretEnquiry(enq.id, regretting.trim()), (x) => { fill(x); setRegretting(null); });
        }}>
          <label className="span-all">Why are we not quoting?<input required minLength={3} maxLength={500} value={regretting}
            onChange={(e) => setRegretting(e.target.value)} /></label>
          <div className="actions">
            <button className="danger" disabled={busy}>Regret</button>
            <button type="button" className="link" onClick={() => setRegretting(null)}>Keep open</button>
          </div>
        </form>
      )}

      <form className="card" onSubmit={save} aria-label="Enquiry">
        <fieldset disabled={!editable || busy} className="form-grid">
          <label>Customer
            {editable ? (
              <select aria-label="Customer" required value={form.customerId}
                onChange={(e) => setForm({ ...form, customerId: e.target.value, leadId: e.target.value === form.customerId ? form.leadId : '' })}>
                <option value="">Choose…</option>
                {customers.map((c) => <option key={c.id} value={c.id}>{c.name}{c.city ? ` · ${c.city}` : ''}</option>)}
                {enq && !customers.some((c) => c.id === enq.customerId) && <option value={enq.customerId}>{enq.customerName}</option>}
              </select>
            ) : <span>{enq?.customerName ?? '—'}</span>}
          </label>
          <label>Enquiry date<input type="date" required max={today()} value={form.enquiryDate} onChange={(e) => setForm({ ...form, enquiryDate: e.target.value })} /></label>
          <label>Their ref. (RFQ no.)<input maxLength={50} value={form.customerRef} onChange={(e) => setForm({ ...form, customerRef: e.target.value })} /></label>
          <label>Required by<input type="date" min={form.enquiryDate} value={form.requiredBy} onChange={(e) => setForm({ ...form, requiredBy: e.target.value })} /></label>
        </fieldset>

        <div className="table-wrap">
          <table aria-label="Items asked for" className="lines">
            <thead>
              <tr><th>#</th><th>Item (from the master)</th><th>or description</th><th className="num">Quantity</th>
                <th className="num">Target rate</th>{editable && <th />}</tr>
            </thead>
            <tbody>
              {lines.map((l, i) => {
                const saved = enq?.lines[i];
                const item = itemById.get(l.productId);
                return (
                  <tr key={i}>
                    <td>{i + 1}</td>
                    <td>{editable ? (
                      <select aria-label={`Item ${i + 1}`} value={l.productId} onChange={(e) => setLine(i, { productId: e.target.value })}>
                        <option value="">— Not in the master —</option>
                        {items.map((it) => <option key={it.id} value={it.id}>{it.sku} · {it.name}</option>)}
                      </select>
                    ) : saved?.sku ? `${saved.sku} · ${saved.productName}` : '—'}</td>
                    <td>{editable
                      ? <input aria-label={`Description ${i + 1}`} maxLength={300} required={!l.productId} value={l.description}
                          placeholder={item ? 'Optional note' : 'Describe the item (drawing, size…)'}
                          onChange={(e) => setLine(i, { description: e.target.value })} />
                      : l.description || '—'}</td>
                    <td className="num">{editable ? <input aria-label={`Quantity ${i + 1}`} type="number" min={1} step={1} required value={l.quantity}
                      onChange={(e) => setLine(i, { quantity: e.target.value })} /> : `${num.format(Number(l.quantity))} ${saved?.uom ?? ''}`}</td>
                    <td className="num">{editable ? <input aria-label={`Target rate ${i + 1}`} type="number" min={0} step="0.01" value={l.targetRate}
                      onChange={(e) => setLine(i, { targetRate: e.target.value })} /> : l.targetRate ? inr.format(Number(l.targetRate)) : '—'}</td>
                    {editable && (
                      <td><button type="button" className="link danger" aria-label={`Remove line ${i + 1}`} disabled={lines.length === 1}
                        onClick={() => setLines(lines.filter((_, j) => j !== i))}>Remove</button></td>
                    )}
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
        {editable && <button type="button" className="link" onClick={() => setLines([...lines, emptyLine()])}>+ Add item</button>}

        <fieldset disabled={!editable || busy} className="form-grid">
          <label className="span-all">Remarks<input maxLength={500} value={form.remarks} onChange={(e) => setForm({ ...form, remarks: e.target.value })} /></label>
        </fieldset>
        {editable && (
          <div className="actions">
            <button disabled={busy || !form.customerId}>{busy ? 'Saving…' : 'Save'}</button>
            <span className="hint">Items not in the master yet can be described; add them to Items before quoting.</span>
          </div>
        )}
      </form>

      {enq && (
        <>
          <ChecklistEditor kind="Feasibility" title="Feasibility study" answers={enq.feasibilityAnswers}
            editable={enq.status === 'Open' && can(PAGE, 'update')} results={RESULTS} remarksFor={['Not Feasible']}
            result={enq.feasibility === 'Pending' ? null : enq.feasibility} remarks={enq.feasibilityRemarks} busy={busy}
            submitLabel="Record feasibility"
            onSubmit={(result, remarks, answers) => void act(result === 'Feasible' ? 'Recorded: feasible. A quotation can be made now.' : 'Recorded: not feasible.',
              () => api.recordFeasibility(enq.id, result as Feasibility, remarks, answers), fill)} />
          {enq.feasibilityBy && (
            <p className="hint">Feasibility recorded by {enq.feasibilityBy}{enq.feasibilityAt ? ` on ${fmtDate(enq.feasibilityAt)}` : ''}
              {enq.feasibilityRemarks ? `: ${enq.feasibilityRemarks}` : '.'}</p>
          )}
        </>
      )}

      {enq && enq.quotations.length > 0 && (
        <section className="card" aria-label="Quotations">
          <h2>Quotations</h2>
          <ul className="doc-links">{enq.quotations.map((q) => (
            <li key={q.id}>{can('quotations', 'read') ? <Link to={`${QUOTATION_ROUTE}/${q.id}`}>{q.number}</Link> : q.number} ·{' '}
              {fmtDate(q.date)} · {inr.format(q.amount)} <DocPill status={q.status} /></li>
          ))}</ul>
        </section>
      )}
    </>
  );
}
