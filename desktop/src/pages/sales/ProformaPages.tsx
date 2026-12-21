import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import {
  api, type CustomerPo, type DocumentLink, type PagedResult, type ProformaInvoice, type ProformaInvoiceSummary, type UpsertProformaInvoice,
} from '../../api/client';
import { TermList, termListId } from '../../components/MasterSuggestions';
import { usePermissions } from '../../auth/PermissionsContext';
import { errorText, fmtDate, inr, num, today } from '../inventory/format';
import { DocPill, PO_ROUTE, PROFORMA_ROUTE, Pager, useDocAction } from './shared';

const PAGE = 'proforma-invoices';
const r2 = (v: number) => Math.round(v * 100) / 100;
/** Issued is how a submitted proforma reads to people. */
const Pill = ({ status }: { status: string }) => <DocPill status={status} label={status === 'Submitted' ? 'Issued' : undefined} />;

/** Sales & Labour Work › Invoices › Proforma Invoices. */
export function ProformaInvoicesPage() {
  const { can } = usePermissions();
  const [f, setF] = useState({ status: '', search: '', page: 1 });
  const [search, setSearch] = useState('');
  const [data, setData] = useState<PagedResult<ProformaInvoiceSummary> | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => { const t = setTimeout(() => setF((x) => (x.search === search ? x : { ...x, search, page: 1 })), 300); return () => clearTimeout(t); }, [search]);
  useEffect(() => {
    let alive = true;
    api.proformaInvoices(f).then((d) => alive && setData(d)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [f]);

  return (
    <>
      <div className="page-head">
        <h1>Proforma invoices</h1>
        {can(PAGE, 'write') && <Link className="button" to={`${PROFORMA_ROUTE}/new`}>New proforma invoice</Link>}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      <div className="card toolbar">
        <label>Status
          <select aria-label="Status" value={f.status} onChange={(e) => setF({ ...f, status: e.target.value, page: 1 })}>
            <option value="">All</option><option value="Draft">Draft</option><option value="Submitted">Issued</option>
            <option value="Cancelled">Cancelled</option>
          </select>
        </label>
        <label className="grow">Search<input type="search" placeholder="Proforma number, P.O. or customer" value={search}
          onChange={(e) => setSearch(e.target.value)} /></label>
      </div>
      <div className="card table-wrap">
        <table aria-label="Proforma invoices">
          <thead>
            <tr><th>Number</th><th>Date</th><th>Customer</th><th>P.O.</th><th>Valid until</th><th className="num">Total</th>
              <th className="num">Advance</th><th>Status</th></tr>
          </thead>
          <tbody>
            {data?.items.map((p) => (
              <tr key={p.id}>
                <td><Link to={`${PROFORMA_ROUTE}/${p.id}`}>{p.number}</Link></td>
                <td>{fmtDate(p.proformaDate)}</td><td>{p.customerName}</td><td>{p.customerPoNumber}</td>
                <td>{p.validUntil ? fmtDate(p.validUntil) : '—'}{p.isExpired && <> <span className="tag">Expired</span></>}</td>
                <td className="num">{inr.format(p.grandTotal)}</td><td className="num">{p.advanceAmount ? inr.format(p.advanceAmount) : '—'}</td>
                <td><Pill status={p.status} /></td>
              </tr>
            ))}
          </tbody>
        </table>
        {data && data.items.length === 0 && <p className="hint">No proforma invoices found.</p>}
        {data && <Pager page={f.page} total={data.total} pageSize={data.pageSize} onPage={(page) => setF({ ...f, page })} />}
      </div>
    </>
  );
}

interface Row { customerPoLineId: string; qty: string }

/**
 * /sales/proforma-invoices/new[?poId=] and /:id: lines of a confirmed P.O. at its rate and GST (quantity up to what is still
 * to invoice), advance %, valid until; Issue makes it final and printable.
 */
export function ProformaInvoicePage() {
  const { id } = useParams();
  const [params] = useSearchParams();
  const isNew = !id || id === 'new';
  const navigate = useNavigate();
  const { can } = usePermissions();
  const [pi, setPi] = useState<ProformaInvoice | null>(null);
  const [openPos, setOpenPos] = useState<DocumentLink[]>([]);
  const [po, setPo] = useState<CustomerPo | null>(null);
  const [rows, setRows] = useState<Row[]>([]);
  const [form, setForm] = useState({
    customerPoId: params.get('poId') ?? '', proformaDate: today(), validUntil: '', advancePercent: '0', paymentTerms: '', remarks: '',
  });
  const { busy, error, setError, notice, act } = useDocAction();
  const editable = isNew ? can(PAGE, 'write') : pi?.status === 'Draft' && can(PAGE, 'update');

  useEffect(() => {
    if (!editable || !isNew) return;
    let alive = true;
    api.lookupOpenPos().then((r) => alive && setOpenPos(r)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [editable, isNew, setError]);

  const fill = useCallback((p: ProformaInvoice) => {
    setPi(p);
    setForm({ customerPoId: p.customerPoId, proformaDate: p.proformaDate, validUntil: p.validUntil ?? '', advancePercent: String(p.advancePercent),
      paymentTerms: p.paymentTerms ?? '', remarks: p.remarks ?? '' });
  }, []);
  useEffect(() => { if (!isNew) api.proformaInvoice(id!).then(fill).catch((e) => setError(errorText(e))); }, [id, isNew, fill, setError]);

  // The P.O.'s lines: a new proforma offers everything still to invoice, a draft keeps its own quantities.
  useEffect(() => {
    if (!editable || !form.customerPoId) { setPo(null); return; }
    let alive = true;
    api.customerPo(form.customerPoId).then((p) => {
      if (!alive) return;
      setPo(p);
      setRows(p.lines.map((l) => {
        const mine = pi?.lines.find((x) => x.customerPoLineId === l.id);
        return { customerPoLineId: l.id, qty: mine ? String(mine.quantity) : isNew && l.toInvoice > 0 ? String(l.toInvoice) : '' };
      }));
    }).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [editable, form.customerPoId, isNew, pi, setError]);

  const payload = (): UpsertProformaInvoice => ({
    customerPoId: form.customerPoId, proformaDate: form.proformaDate || null, validUntil: form.validUntil || null,
    advancePercent: Number(form.advancePercent) || 0, paymentTerms: form.paymentTerms.trim() || null, remarks: form.remarks.trim() || null,
    lines: rows.filter((r) => Number(r.qty) > 0).map((r) => ({ customerPoLineId: r.customerPoLineId, quantity: Number(r.qty) })),
  });

  // Same maths as the API: per line qty × rate and GST, each to paise; total to the rupee; advance % of it to the rupee.
  const draftTotals = (() => {
    const lines = (po?.lines ?? []).map((l, i) => {
      const amount = r2((Number(rows[i]?.qty) || 0) * l.rate);
      return { amount, tax: r2(amount * l.taxRate / 100) };
    });
    const exact = lines.reduce((s, t) => s + t.amount + t.tax, 0);
    const grand = Math.round(exact);
    return { sub: lines.reduce((s, t) => s + t.amount, 0), tax: lines.reduce((s, t) => s + t.tax, 0), grand,
      advance: Math.round(grand * (Number(form.advancePercent) || 0) / 100) };
  })();

  async function save(e: FormEvent) {
    e.preventDefault();
    if (payload().lines.length === 0) { setError('Enter a quantity on at least one line.'); return; }
    await act('Draft saved. Issue it to send it to the customer.',
      () => (isNew ? api.createProformaInvoice(payload()) : api.updateProformaInvoice(pi!.id, payload())), (saved) => {
        fill(saved);
        if (isNew) navigate(`${PROFORMA_ROUTE}/${saved.id}`, { replace: true });
      });
  }
  const setRow = (i: number, qty: string) => setRows(rows.map((r, j) => (j === i ? { ...r, qty } : r)));

  return (
    <>
      <p className="crumbs"><Link to={PROFORMA_ROUTE}>Proforma invoices</Link> › {isNew ? 'New' : pi?.number ?? '…'}</p>
      <div className="page-head">
        <h1>
          {isNew ? 'New proforma invoice' : pi?.number ?? 'Proforma invoice'} {pi && <Pill status={pi.status} />}
          {pi?.isExpired && <> <span className="tag">Expired</span></>}
        </h1>
        {pi && (
          <div className="row-actions">
            <Link className="button" to={`${PROFORMA_ROUTE}/${pi.id}/print`}>Print</Link>
            {pi.status === 'Draft' && can(PAGE, 'update') && (
              <button disabled={busy} onClick={() => act('Issued. Print it and send it to the customer.', () => api.issueProformaInvoice(pi.id), fill)}>
                Issue</button>
            )}
            {pi.status === 'Draft' && can(PAGE, 'delete') && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Delete draft ${pi.number}?`)
                && act('Deleted.', () => api.deleteProformaInvoice(pi.id), () => navigate(PROFORMA_ROUTE))}>Delete draft</button>
            )}
            {pi.status === 'Submitted' && can(PAGE, 'delete') && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Cancel ${pi.number}?`)
                && act('Cancelled.', () => api.cancelProformaInvoice(pi.id), fill)}>Cancel proforma</button>
            )}
          </div>
        )}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      {notice && <p role="status" className="ok">{notice}</p>}

      <form className="card" onSubmit={save} aria-label="Proforma invoice">
        <fieldset disabled={!editable || busy} className="form-grid">
          <label>Customer P.O.
            {editable && isNew ? (
              <select aria-label="Customer P.O." required value={form.customerPoId} onChange={(e) => setForm({ ...form, customerPoId: e.target.value })}>
                <option value="">Choose a confirmed P.O.…</option>
                {openPos.map((p) => <option key={p.id} value={p.id}>{`${p.number} · ${p.detail ?? ''}`}</option>)}
              </select>
            ) : (
              <span>{pi ? (can('customer-pos', 'read')
                ? <Link to={`${PO_ROUTE}/${pi.customerPoId}`}>{pi.customerPoNumber}</Link> : pi.customerPoNumber) : '—'}</span>
            )}
            {(pi || po) && <span className="hint">{pi ? `${pi.customerName} · ref. ${pi.customerPoNo}` : `${po!.customerName} · ref. ${po!.customerPoNo}`}</span>}
          </label>
          <label>Date<input type="date" required max={today()} value={form.proformaDate} onChange={(e) => setForm({ ...form, proformaDate: e.target.value })} /></label>
          <label>Valid until<input type="date" min={form.proformaDate} value={form.validUntil} onChange={(e) => setForm({ ...form, validUntil: e.target.value })} /></label>
          <label>Advance %<input type="number" min={0} max={100} step="0.01" required value={form.advancePercent}
            onChange={(e) => setForm({ ...form, advancePercent: e.target.value })} /></label>
          <label className="span-all">Payment terms<input maxLength={200} list={termListId('Payment')} value={form.paymentTerms} placeholder="e.g. 30% advance, balance before dispatch"
            onChange={(e) => setForm({ ...form, paymentTerms: e.target.value })} /><TermList kind="Payment" /></label>
        </fieldset>

        <div className="table-wrap">
          <table aria-label="Items" className="lines">
            <thead>
              {editable
                ? <tr><th>#</th><th>Item</th><th className="num">Ordered</th><th className="num">To invoice</th><th className="num">Rate</th>
                  <th className="num">GST %</th><th className="num">Quantity</th></tr>
                : <tr><th>#</th><th>Item</th><th>HSN</th><th className="num">Quantity</th><th className="num">Rate</th><th className="num">Taxable</th>
                  <th className="num">GST %</th><th className="num">GST</th><th className="num">Amount</th></tr>}
            </thead>
            <tbody>
              {editable ? po?.lines.map((l, i) => (
                <tr key={l.id}>
                  <td>{l.lineNo}</td><td>{l.sku} · {l.productName}</td>
                  <td className="num">{num.format(l.quantity)} {l.uom ?? ''}</td><td className="num">{num.format(l.toInvoice)}</td>
                  <td className="num">{inr.format(l.rate)}</td><td className="num">{l.taxRate}</td>
                  <td className="num"><input aria-label={`Quantity line ${l.lineNo}`} type="number" min={0} max={l.toInvoice} step={1}
                    value={rows[i]?.qty ?? ''} onChange={(e) => setRow(i, e.target.value)} /></td>
                </tr>
              )) : pi?.lines.map((l) => (
                <tr key={l.lineNo}>
                  <td>{l.lineNo}</td><td>{l.sku} · {l.productName}</td><td>{l.hsnCode ?? '—'}</td>
                  <td className="num">{num.format(l.quantity)} {l.uom ?? ''}</td><td className="num">{inr.format(l.rate)}</td>
                  <td className="num">{inr.format(l.amount)}</td><td className="num">{l.taxRate}</td><td className="num">{inr.format(l.taxAmount)}</td>
                  <td className="num">{inr.format(l.total)}</td>
                </tr>
              ))}
            </tbody>
          </table>
          {editable && isNew && openPos.length === 0 && (
            <p className="hint">No confirmed customer P.O. is open. Authorize one in Planning › Authorisation first.</p>
          )}
        </div>
        <table className="totals" aria-label="Totals">
          <tbody>
            <tr><th>Taxable</th><td className="num">{inr.format(editable ? draftTotals.sub : pi?.subTotal ?? 0)}</td></tr>
            <tr><th>GST</th><td className="num">{inr.format(editable ? draftTotals.tax : pi?.taxTotal ?? 0)}</td></tr>
            <tr className="grand"><th>Total</th><td className="num">{inr.format(editable ? draftTotals.grand : pi?.grandTotal ?? 0)}</td></tr>
            <tr><th>Advance asked</th><td className="num">{inr.format(editable ? draftTotals.advance : pi?.advanceAmount ?? 0)}</td></tr>
          </tbody>
        </table>

        <fieldset disabled={!editable || busy} className="form-grid">
          <label className="span-all">Remarks<input maxLength={500} value={form.remarks} onChange={(e) => setForm({ ...form, remarks: e.target.value })} /></label>
        </fieldset>
        {editable && (
          <div className="actions">
            <button disabled={busy || !form.customerPoId}>{busy ? 'Saving…' : 'Save draft'}</button>
            <span className="hint">A proforma invoice asks for payment; it moves no stock and isn't a tax invoice.</span>
          </div>
        )}
      </form>
    </>
  );
}

/** /sales/proforma-invoices/:id/print: the built-in A4 layout (outside the app layout; styles in styles.css @media print). */
export function ProformaPrintPage() {
  const { id } = useParams();
  const [pi, setPi] = useState<ProformaInvoice | null>(null);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => { api.proformaInvoice(id!).then(setPi).catch((e) => setError(errorText(e))); }, [id]);
  useEffect(() => { if (pi) document.title = `${pi.number} · ${pi.billingName}`; }, [pi]);

  if (error) return <p role="alert" className="error">{error}</p>;
  if (!pi) return <p className="hint">Loading…</p>;
  const co = pi.company;
  const half = (n: number) => r2(n / 2);
  return (
    <div className="print-page">
      <div className="print-toolbar no-print">
        <Link to={`${PROFORMA_ROUTE}/${pi.id}`}>‹ Back to {pi.number}</Link>
        <span className="hint">Built-in layout</span>
        <button onClick={() => window.print()}>Print</button>
      </div>
      <article className="invoice" aria-label="Proforma invoice">
        {pi.status !== 'Submitted' && <div className="watermark" aria-hidden>{pi.status === 'Draft' ? 'DRAFT' : 'CANCELLED'}</div>}
        <header className="invoice-head">
          <div>
            <h1>{co.name}</h1>
            {co.address && <p className="pre">{co.address}</p>}
            <p>{[co.state, co.phone, co.email].filter(Boolean).join(' · ')}</p>
            {co.taxId && <p><strong>GSTIN:</strong> {co.taxId}</p>}
          </div>
          <div className="invoice-title">
            <h2>Proforma Invoice</h2>
            <dl>
              <dt>Proforma no.</dt><dd>{pi.number}</dd>
              <dt>Date</dt><dd>{fmtDate(pi.proformaDate)}</dd>
              {pi.validUntil && <><dt>Valid until</dt><dd>{fmtDate(pi.validUntil)}</dd></>}
              <dt>Your P.O.</dt><dd>{pi.customerPoNo}</dd>
              <dt>Our ref.</dt><dd>{pi.customerPoNumber}</dd>
            </dl>
          </div>
        </header>
        <section className="invoice-parties">
          <div>
            <h3>Bill to</h3>
            <p><strong>{pi.billingName}</strong></p>
            {pi.billingAddress && <p className="pre">{pi.billingAddress}</p>}
            {pi.billingTaxId && <p>GSTIN: {pi.billingTaxId}</p>}
          </div>
          <div>
            <h3>Payment</h3>
            {pi.paymentTerms && <p>{pi.paymentTerms}</p>}
            {pi.advanceAmount > 0 && <p><strong>Advance payable: {inr.format(pi.advanceAmount)}</strong> ({pi.advancePercent}%)</p>}
            {pi.billingState && <p>Place of supply: {pi.billingState}</p>}
          </div>
        </section>
        <table className="invoice-lines" aria-label="Proforma lines">
          <thead>
            <tr><th>#</th><th>Item</th><th>HSN</th><th className="num">Qty</th><th className="num">Rate</th>
              <th className="num">Taxable</th><th className="num">GST %</th><th className="num">GST</th><th className="num">Amount</th></tr>
          </thead>
          <tbody>
            {pi.lines.map((l) => (
              <tr key={l.lineNo}>
                <td>{l.lineNo}</td><td>{l.productName}<div className="hint">{l.sku}</div></td><td>{l.hsnCode ?? '—'}</td>
                <td className="num">{num.format(l.quantity)} {l.uom ?? ''}</td><td className="num">{inr.format(l.rate)}</td>
                <td className="num">{inr.format(l.amount)}</td><td className="num">{l.taxRate}</td><td className="num">{inr.format(l.taxAmount)}</td>
                <td className="num">{inr.format(l.total)}</td>
              </tr>
            ))}
          </tbody>
        </table>
        <section className="invoice-foot">
          <table className="tax-summary" aria-label="Tax summary">
            <thead>
              <tr><th className="num">GST %</th><th className="num">Taxable</th>
                {pi.isInterState ? <th className="num">IGST</th> : <><th className="num">CGST</th><th className="num">SGST</th></>}</tr>
            </thead>
            <tbody>
              {pi.taxSummary.map((t) => (
                <tr key={t.taxRate}>
                  <td className="num">{t.taxRate}</td><td className="num">{inr.format(t.taxable)}</td>
                  {pi.isInterState ? <td className="num">{inr.format(t.tax)}</td>
                    : <><td className="num">{inr.format(half(t.tax))}</td><td className="num">{inr.format(r2(t.tax - half(t.tax)))}</td></>}
                </tr>
              ))}
            </tbody>
          </table>
          <dl className="invoice-totals">
            <dt>Sub-total</dt><dd>{inr.format(pi.subTotal)}</dd>
            <dt>{pi.isInterState ? 'IGST' : 'CGST + SGST'}</dt><dd>{inr.format(pi.taxTotal)}</dd>
            {pi.roundOff !== 0 && <><dt>Round off</dt><dd>{inr.format(pi.roundOff)}</dd></>}
            <dt className="grand">Total</dt><dd className="grand">{inr.format(pi.grandTotal)}</dd>
            {pi.advanceAmount > 0 && <><dt>Advance ({pi.advancePercent}%)</dt><dd>{inr.format(pi.advanceAmount)}</dd></>}
          </dl>
        </section>
        <p className="words"><strong>Amount in words:</strong> {pi.amountInWords}</p>
        {pi.remarks && <p><strong>Remarks:</strong> {pi.remarks}</p>}
        <footer className="invoice-sign">
          <p className="hint">This is a proforma invoice, not a tax invoice. The tax invoice follows on dispatch.</p>
          <div><p>For {co.name}</p><p className="sign-line">Authorised signatory</p></div>
        </footer>
      </article>
    </div>
  );
}
