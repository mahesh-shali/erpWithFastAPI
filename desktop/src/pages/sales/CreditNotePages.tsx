import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import {
  api, type Company, type CreditNote, type CreditNoteKind, type CreditNoteSourceLine, type CreditNoteSummary, type Customer, type PagedResult,
  type Store, type UpsertCreditNote,
} from '../../api/client';
import { usePermissions } from '../../auth/PermissionsContext';
import { errorText, fmtDate, inr, num, today } from '../inventory/format';
import { poTotals } from '../purchase/PurchaseOrderPages';
import { CREDIT_NOTE_ROUTE, DocPill, INVOICE_ROUTE, Pager, useDocAction } from './shared';

const PAGE = 'credit-notes';
const KINDS: CreditNoteKind[] = ['Sales Return', 'Rate Difference'];
const r2 = (v: number) => Math.round((v + Number.EPSILON) * 100) / 100;

/** Sales › Invoices › Credit Notes: what we owe customers back on issued invoices (goods returned, rate differences). */
export function CreditNotesPage() {
  const { can } = usePermissions();
  const [f, setF] = useState({ status: '', kind: '', search: '', page: 1 });
  const [search, setSearch] = useState('');
  const [data, setData] = useState<PagedResult<CreditNoteSummary> | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => { const t = setTimeout(() => setF((x) => (x.search === search ? x : { ...x, search, page: 1 })), 300); return () => clearTimeout(t); }, [search]);
  useEffect(() => {
    let alive = true;
    api.creditNotes(f).then((d) => alive && setData(d)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [f]);

  return (
    <>
      <div className="page-head">
        <h1>Credit notes</h1>
        {can(PAGE, 'write') && <Link className="button" to={`${CREDIT_NOTE_ROUTE}/new`}>New credit note</Link>}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      <div className="card toolbar">
        <label>Kind
          <select aria-label="Kind" value={f.kind} onChange={(e) => setF({ ...f, kind: e.target.value, page: 1 })}>
            <option value="">All</option>{KINDS.map((k) => <option key={k}>{k}</option>)}
          </select>
        </label>
        <label>Status
          <select aria-label="Status" value={f.status} onChange={(e) => setF({ ...f, status: e.target.value, page: 1 })}>
            <option value="">All</option><option>Draft</option><option>Submitted</option><option>Cancelled</option>
          </select>
        </label>
        <label className="grow">Search<input type="search" placeholder="Number, customer or reason" value={search}
          onChange={(e) => setSearch(e.target.value)} /></label>
      </div>
      <div className="card table-wrap">
        <table aria-label="Credit notes">
          <thead>
            <tr><th>Number</th><th>Date</th><th>Kind</th><th>Customer</th><th>Reason</th><th className="num">Amount</th><th>Status</th></tr>
          </thead>
          <tbody>
            {data?.items.map((d) => (
              <tr key={d.id}>
                <td><Link to={`${CREDIT_NOTE_ROUTE}/${d.id}`}>{d.number}</Link></td>
                <td>{fmtDate(d.noteDate)}</td><td>{d.kind}</td><td>{d.customerName}</td><td>{d.reason}</td>
                <td className="num">{inr.format(d.grandTotal)}</td><td><DocPill status={d.status} /></td>
              </tr>
            ))}
          </tbody>
        </table>
        {data && data.items.length === 0 && <p className="hint">No credit notes found.</p>}
        {data && <Pager page={f.page} total={data.total} pageSize={data.pageSize} onPage={(page) => setF({ ...f, page })} />}
      </div>
    </>
  );
}

/** One issued invoice line. quantity '' or 0 leaves it off the note. */
interface Row {
  lineId: string; invoiceId: string; invoiceNumber: string; sku: string; name: string; uom: string | null; invoiced: number;
  returnable: number; creditable: number; invoiceRate: number; discountPercent: number; taxRate: number; quantity: string; rate: string;
}

/**
 * A draft's own lines first, then every other creditable line of the customer. A new note opened from an invoice fills in only
 * that invoice: a Sales Return everything still returnable at the invoice rate; a Rate Difference the quantity, difference to enter.
 */
function rowsFor(lines: CreditNoteSourceLine[], note: CreditNote | null, kind: CreditNoteKind, invoiceId: string | null): Row[] {
  const byId = new Map(lines.map((l) => [l.salesInvoiceLineId, l]));
  const ret = kind === 'Sales Return';
  const own: Row[] = note?.lines.map((l) => {
    const s = byId.get(l.salesInvoiceLineId);
    return {
      lineId: l.salesInvoiceLineId, invoiceId: l.salesInvoiceId, invoiceNumber: l.invoiceNumber, sku: l.sku, name: l.productName, uom: l.uom,
      invoiced: s?.quantity ?? l.quantity, returnable: s?.returnable ?? l.quantity, creditable: s?.creditable ?? l.amount,
      invoiceRate: s?.rate ?? l.rate, discountPercent: l.discountPercent, taxRate: l.taxRate, quantity: String(l.quantity), rate: String(l.rate),
    };
  }) ?? [];
  const onNote = new Set(own.map((r) => r.lineId));
  const rest = lines.filter((l) => !onNote.has(l.salesInvoiceLineId) && (!ret || l.returnable > 0)).map((l): Row => {
    const prefill = !note && !!invoiceId && invoiceId === l.salesInvoiceId;
    return {
      lineId: l.salesInvoiceLineId, invoiceId: l.salesInvoiceId, invoiceNumber: l.invoiceNumber, sku: l.sku, name: l.productName, uom: l.uom,
      invoiced: l.quantity, returnable: l.returnable, creditable: l.creditable, invoiceRate: l.rate,
      discountPercent: ret ? l.discountPercent : 0, taxRate: l.taxRate,
      quantity: prefill ? String(ret ? l.returnable : l.quantity) : '', rate: ret ? String(l.rate) : '',
    };
  });
  return [...own, ...rest];
}

/** /sales/credit-notes/new[?kind=&customerId=&invoiceId=] and /:id. */
export function CreditNotePage() {
  const { id } = useParams();
  const [params] = useSearchParams();
  const isNew = !id || id === 'new';
  const navigate = useNavigate();
  const { can } = usePermissions();
  const [customers, setCustomers] = useState<Customer[]>([]);
  const [stores, setStores] = useState<Store[]>([]);
  const [note, setNote] = useState<CreditNote | null>(null);
  const [rows, setRows] = useState<Row[]>([]);
  const startKind = (KINDS as string[]).includes(params.get('kind') ?? '') ? params.get('kind') as CreditNoteKind : 'Sales Return';
  const [form, setForm] = useState({
    kind: startKind, customerId: params.get('customerId') ?? '', noteDate: today(), storeId: '', reason: '', remarks: '',
  });
  const { busy, error, setError, notice, act } = useDocAction();
  const invoiceId = params.get('invoiceId');

  const editable = isNew ? can(PAGE, 'write') : note?.status === 'Draft' && can(PAGE, 'update');
  const ret = form.kind === 'Sales Return';

  useEffect(() => {
    if (!editable) return;
    let alive = true;
    Promise.all([api.lookupCustomers(), api.lookupStores()]).then(([c, s]) => {
      if (!alive) return;
      setCustomers(c);
      setStores(s);
      setForm((f) => (f.storeId ? f : { ...f, storeId: s.find((x) => x.isDefault)?.id ?? s[0]?.id ?? '' }));
    }).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [editable, setError]);

  const fill = useCallback((d: CreditNote) => {
    setNote(d);
    setForm({ kind: d.kind, customerId: d.customerId, noteDate: d.noteDate, storeId: d.storeId ?? '', reason: d.reason, remarks: d.remarks ?? '' });
  }, []);
  useEffect(() => { if (!isNew) api.creditNote(id!).then(fill).catch((e) => setError(errorText(e))); }, [id, isNew, fill, setError]);

  useEffect(() => {
    if (!editable || !form.customerId) { setRows([]); return; }
    let alive = true;
    api.creditNoteSources(form.customerId).then((l) => alive && setRows(rowsFor(l, note, form.kind, invoiceId)))
      .catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [editable, form.customerId, form.kind, note, invoiceId, setError]);

  const n = (s: string) => Number(s) || 0;
  const chosen = rows.filter((r) => n(r.quantity) > 0);
  const t = poTotals(chosen.map((r) => ({ quantity: r.quantity, rate: r.rate, discountPercent: String(r.discountPercent), taxRate: String(r.taxRate) })),
    { freight: 0, pf: 0, insurance: 0, other: 0 });
  const lineAmount = (r: Row) => r2(r2(n(r.quantity) * n(r.rate)) * (100 - r.discountPercent) / 100);

  const payload = (): UpsertCreditNote => ({
    customerId: form.customerId, kind: form.kind, noteDate: form.noteDate || null, storeId: ret ? form.storeId || null : null,
    reason: form.reason.trim(), remarks: form.remarks.trim() || null,
    lines: chosen.map((r) => ({ salesInvoiceLineId: r.lineId, quantity: n(r.quantity), rate: n(r.rate) })),
  });

  async function save(e: FormEvent) {
    e.preventDefault();
    if (chosen.length === 0) { setError('Enter a quantity for at least one line.'); return; }
    const noRate = chosen.find((r) => n(r.rate) <= 0);
    if (noRate) { setError(`${noRate.sku}: enter the ${ret ? 'rate' : 'difference per unit'}.`); return; }
    await act('Draft saved. Submit it to credit the customer.',
      () => (isNew ? api.createCreditNote(payload()) : api.updateCreditNote(note!.id, payload())), (saved) => {
        fill(saved);
        if (isNew) navigate(`${CREDIT_NOTE_ROUTE}/${saved.id}`, { replace: true });
      });
  }
  const setRow = (i: number, patch: Partial<Row>) => setRows(rows.map((r, j) => (j === i ? { ...r, ...patch } : r)));
  const half = (v: number) => r2(v / 2);
  const invoiceLink = (docId: string, number: string) =>
    (can('sales-invoices', 'read') ? <Link to={`${INVOICE_ROUTE}/${docId}`}>{number}</Link> : number);
  const customer = customers.find((c) => c.id === form.customerId);
  const shown = note && !editable ? { sub: note.subTotal, tax: note.taxTotal, roundOff: note.roundOff, grand: note.grandTotal } : t;

  return (
    <>
      <p className="crumbs"><Link to={CREDIT_NOTE_ROUTE}>Credit notes</Link> › {isNew ? 'New' : note?.number ?? '…'}</p>
      <div className="page-head">
        <h1>{isNew ? 'New credit note' : note?.number ?? 'Credit note'} {note && <DocPill status={note.status} />}</h1>
        {note && (
          <div className="row-actions">
            <Link className="button" to={`${CREDIT_NOTE_ROUTE}/${note.id}/print`}>Print</Link>
            {note.status === 'Draft' && can(PAGE, 'update') && (
              <button disabled={busy} onClick={() => act(note.kind === 'Sales Return'
                ? 'Submitted. The goods are back in stock and the customer is credited.' : 'Submitted. The customer is credited.',
              () => api.submitCreditNote(note.id), fill)}>Submit</button>
            )}
            {note.status === 'Draft' && can(PAGE, 'delete') && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Delete draft ${note.number}?`)
                && act('Deleted.', () => api.deleteCreditNote(note.id), () => navigate(CREDIT_NOTE_ROUTE))}>Delete draft</button>
            )}
            {note.status === 'Submitted' && can(PAGE, 'delete') && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Cancel ${note.number}?`)
                && act('Cancelled. The credit is withdrawn.', () => api.cancelCreditNote(note.id), fill)}>Cancel note</button>
            )}
          </div>
        )}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      {notice && <p role="status" className="ok">{notice}</p>}

      <form className="card" onSubmit={save} aria-label="Credit note">
        <fieldset disabled={!editable || busy} className="form-grid">
          <label>Kind
            {editable && isNew ? (
              <select aria-label="Kind" value={form.kind} onChange={(e) => setForm({ ...form, kind: e.target.value as CreditNoteKind })}>
                {KINDS.map((k) => <option key={k}>{k}</option>)}
              </select>
            ) : <span>{form.kind}</span>}
            <span className="hint">{ret ? 'The customer sent goods back.' : 'The customer was billed more than agreed.'}</span>
          </label>
          <label>Customer
            {editable && isNew ? (
              <select aria-label="Customer" required value={form.customerId} onChange={(e) => setForm({ ...form, customerId: e.target.value })}>
                <option value="">Choose…</option>
                {customers.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
              </select>
            ) : <span>{note?.customerName ?? customer?.name ?? '—'}</span>}
            {(note?.customerTaxId ?? customer?.taxId) && <span className="hint">GSTIN {note?.customerTaxId ?? customer?.taxId}</span>}
          </label>
          <label>Date<input type="date" required max={today()} value={form.noteDate} onChange={(e) => setForm({ ...form, noteDate: e.target.value })} /></label>
          {ret && (
            <label>Return to store
              {editable ? (
                <select aria-label="Return to store" required value={form.storeId} onChange={(e) => setForm({ ...form, storeId: e.target.value })}>
                  {stores.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
                </select>
              ) : <span>{note?.store ?? '—'}</span>}
            </label>
          )}
          <label className="span-all">Reason<input required minLength={3} maxLength={200} value={form.reason}
            placeholder={ret ? 'e.g. Returned: damaged in transit' : 'e.g. Price revised after the invoice'}
            onChange={(e) => setForm({ ...form, reason: e.target.value })} /></label>
        </fieldset>

        <div className="table-wrap">
          <table aria-label="Lines" className="lines">
            <thead>
              <tr><th>Invoice</th><th>Item</th>
                <th className="num">{ret ? 'Returnable' : 'Invoiced'}</th><th className="num">Quantity</th>
                <th className="num">{ret ? 'Rate' : 'Difference / unit'}</th><th className="num">Disc %</th><th className="num">GST %</th>
                <th className="num">Amount</th></tr>
            </thead>
            <tbody>
              {editable ? rows.map((r, i) => (
                <tr key={r.lineId}>
                  <td>{invoiceLink(r.invoiceId, r.invoiceNumber)}</td>
                  <td>{r.sku} · {r.name}</td>
                  <td className="num">{num.format(ret ? r.returnable : r.invoiced)} {r.uom ?? ''}
                    <span className="hint">at {inr.format(r.invoiceRate)}; {inr.format(r.creditable)} left to credit</span></td>
                  <td className="num"><input aria-label={`Quantity ${r.sku} ${r.invoiceNumber}`} type="number" min={0}
                    max={ret ? r.returnable : r.invoiced} step={1} value={r.quantity} onChange={(e) => setRow(i, { quantity: e.target.value })} /></td>
                  <td className="num"><input aria-label={`${ret ? 'Rate' : 'Difference'} ${r.sku} ${r.invoiceNumber}`} type="number" min={0}
                    max={r.invoiceRate} step="0.01" value={r.rate} onChange={(e) => setRow(i, { rate: e.target.value })} /></td>
                  <td className="num">{r.discountPercent}</td><td className="num">{r.taxRate}</td>
                  <td className="num">{inr.format(n(r.quantity) > 0 ? lineAmount(r) : 0)}</td>
                </tr>
              )) : note?.lines.map((l) => (
                <tr key={l.id}>
                  <td>{invoiceLink(l.salesInvoiceId, l.invoiceNumber)}</td><td>{l.sku} · {l.productName}</td><td className="num">—</td>
                  <td className="num">{num.format(l.quantity)} {l.uom ?? ''}</td><td className="num">{inr.format(l.rate)}</td>
                  <td className="num">{l.discountPercent}</td><td className="num">{l.taxRate}</td><td className="num">{inr.format(l.amount)}</td>
                </tr>
              ))}
            </tbody>
          </table>
          {editable && form.customerId && rows.length === 0 && (
            <p className="hint">{ret ? 'This customer has no issued invoice with goods left to return.' : 'This customer has no issued invoice left to credit.'}</p>
          )}
        </div>

        <fieldset disabled={!editable || busy} className="form-grid">
          <label className="span-all">Remarks<input maxLength={500} value={form.remarks} onChange={(e) => setForm({ ...form, remarks: e.target.value })} /></label>
        </fieldset>

        <table className="totals" aria-label="Totals">
          <tbody>
            <tr><th>Taxable</th><td className="num">{inr.format(shown.sub)}</td></tr>
            {note && !editable ? (note.isInterState
              ? <tr><th>IGST</th><td className="num">{inr.format(note.taxTotal)}</td></tr>
              : <>
                <tr><th>CGST</th><td className="num">{inr.format(half(note.taxTotal))}</td></tr>
                <tr><th>SGST</th><td className="num">{inr.format(r2(note.taxTotal - half(note.taxTotal)))}</td></tr>
              </>)
              : <tr><th>GST</th><td className="num">{inr.format(shown.tax)}</td></tr>}
            <tr><th>Round off</th><td className="num">{inr.format(shown.roundOff)}</td></tr>
            <tr className="grand"><th>Total credit</th><td className="num">{inr.format(shown.grand)}</td></tr>
          </tbody>
        </table>
        {note && !editable && <p className="hint">{note.amountInWords}</p>}

        {editable && (
          <div className="actions">
            <button disabled={busy || !form.customerId}>{busy ? 'Saving…' : 'Save draft'}</button>
            <span className="hint">{ret ? 'On submit the goods come back into the store at the cost they left at.' : 'No stock moves. GST follows the invoice line.'}</span>
          </div>
        )}
      </form>
    </>
  );
}

/** /sales/credit-notes/:id/print — A4 credit note with the GST split, for the customer. */
export function CreditNotePrintPage() {
  const { id } = useParams();
  const [cn, setCn] = useState<CreditNote | null>(null);
  const [co, setCo] = useState<Company | null>(null);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => {
    Promise.all([api.creditNote(id!), api.company()]).then(([n, c]) => { setCn(n); setCo(c); }).catch((e) => setError(errorText(e)));
  }, [id]);
  useEffect(() => { if (cn) document.title = `${cn.number} · ${cn.customerName}`; }, [cn]);

  if (error) return <p role="alert" className="error">{error}</p>;
  if (!cn || !co) return <p className="hint">Loading…</p>;
  const half = (v: number) => r2(v / 2);
  const invoices = [...new Set(cn.lines.map((l) => l.invoiceNumber))];
  return (
    <div className="print-page">
      <div className="print-toolbar no-print">
        <Link to={`${CREDIT_NOTE_ROUTE}/${cn.id}`}>‹ Back to {cn.number}</Link>
        <span className="hint">Built-in layout</span>
        <button onClick={() => window.print()}>Print</button>
      </div>
      <article className="invoice" aria-label="Credit note">
        {cn.status !== 'Submitted' && <div className="watermark" aria-hidden>{cn.status === 'Draft' ? 'DRAFT' : 'CANCELLED'}</div>}
        <header className="invoice-head">
          <div>
            <h1>{co.name}</h1>
            {co.address && <p className="pre">{co.address}</p>}
            <p>{[co.state, co.phone, co.email].filter(Boolean).join(' · ')}</p>
            {co.taxId && <p><strong>GSTIN:</strong> {co.taxId}</p>}
          </div>
          <div className="invoice-title">
            <h2>Credit Note</h2>
            <dl>
              <dt>Credit note no.</dt><dd>{cn.number}</dd>
              <dt>Date</dt><dd>{fmtDate(cn.noteDate)}</dd>
              <dt>Against invoice</dt><dd>{invoices.join(', ')}</dd>
              <dt>Kind</dt><dd>{cn.kind}</dd>
            </dl>
          </div>
        </header>
        <section className="invoice-parties">
          <div>
            <h3>Credit to</h3>
            <p><strong>{cn.customerName}</strong></p>
            {cn.customerTaxId && <p>GSTIN: {cn.customerTaxId}</p>}
            {cn.customerState && <p>State: {cn.customerState}</p>}
          </div>
          <div>
            <h3>Reason</h3>
            <p>{cn.reason}</p>
          </div>
        </section>
        <table className="invoice-lines" aria-label="Credit note lines">
          <thead>
            <tr><th>#</th><th>Item</th><th>HSN</th><th className="num">Qty</th>
              <th className="num">{cn.kind === 'Sales Return' ? 'Rate' : 'Difference / unit'}</th><th className="num">Disc. %</th>
              <th className="num">Taxable</th><th className="num">GST %</th><th className="num">GST</th><th className="num">Amount</th></tr>
          </thead>
          <tbody>
            {cn.lines.map((l) => (
              <tr key={l.lineNo}>
                <td>{l.lineNo}</td><td>{l.productName}<div className="hint">{l.sku} · {l.invoiceNumber}</div></td><td>{l.hsnCode ?? '—'}</td>
                <td className="num">{num.format(l.quantity)} {l.uom ?? ''}</td><td className="num">{inr.format(l.rate)}</td>
                <td className="num">{l.discountPercent || '—'}</td><td className="num">{inr.format(l.amount)}</td>
                <td className="num">{l.taxRate}</td><td className="num">{inr.format(l.taxAmount)}</td>
                <td className="num">{inr.format(r2(l.amount + l.taxAmount))}</td>
              </tr>
            ))}
          </tbody>
        </table>
        <section className="invoice-foot">
          <div />
          <dl className="invoice-totals">
            <dt>Taxable</dt><dd>{inr.format(cn.subTotal)}</dd>
            {cn.isInterState ? <><dt>IGST</dt><dd>{inr.format(cn.taxTotal)}</dd></>
              : <><dt>CGST</dt><dd>{inr.format(half(cn.taxTotal))}</dd><dt>SGST</dt><dd>{inr.format(r2(cn.taxTotal - half(cn.taxTotal)))}</dd></>}
            {cn.roundOff !== 0 && <><dt>Round off</dt><dd>{inr.format(cn.roundOff)}</dd></>}
            <dt className="grand">Total credit</dt><dd className="grand">{inr.format(cn.grandTotal)}</dd>
          </dl>
        </section>
        <p className="words"><strong>Amount in words:</strong> {cn.amountInWords}</p>
        {cn.remarks && <p><strong>Remarks:</strong> {cn.remarks}</p>}
        <footer className="invoice-sign">
          <p className="hint">This is a computer-generated credit note.</p>
          <div><p>For {co.name}</p><p className="sign-line">Authorised signatory</p></div>
        </footer>
      </article>
    </div>
  );
}
