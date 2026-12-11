import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import {
  api, type DebitableLine, type DebitNote, type DebitNoteKind, type DebitNoteSummary, type PagedResult, type UpsertDebitNote, type Vendor,
} from '../../api/client';
import { usePermissions } from '../../auth/PermissionsContext';
import { errorText, fmtDate, inr, num, today } from '../inventory/format';
import { DocPill, Pager, useDocAction } from '../sales/shared';
import { poTotals } from './PurchaseOrderPages';
import { BILL_ROUTE, DEBIT_NOTE_ROUTE, GRN_ROUTE } from './routes';

const PAGE = 'debit-notes';
const KINDS: DebitNoteKind[] = ['Rejection', 'Rate Difference'];
const r2 = (v: number) => Math.round((v + Number.EPSILON) * 100) / 100;

/** Purchase & Subcontract › Bills › Debit Notes: what vendors owe back (returned rejections, rate differences). */
export function DebitNotesPage() {
  const { can } = usePermissions();
  const [f, setF] = useState({ status: '', kind: '', search: '', page: 1 });
  const [search, setSearch] = useState('');
  const [data, setData] = useState<PagedResult<DebitNoteSummary> | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => { const t = setTimeout(() => setF((x) => (x.search === search ? x : { ...x, search, page: 1 })), 300); return () => clearTimeout(t); }, [search]);
  useEffect(() => {
    let alive = true;
    api.debitNotes(f).then((d) => alive && setData(d)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [f]);

  return (
    <>
      <div className="page-head">
        <h1>Debit notes</h1>
        {can(PAGE, 'write') && <Link className="button" to={`${DEBIT_NOTE_ROUTE}/new`}>New debit note</Link>}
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
        <label className="grow">Search<input type="search" placeholder="Number, vendor or reason" value={search}
          onChange={(e) => setSearch(e.target.value)} /></label>
      </div>
      <div className="card table-wrap">
        <table aria-label="Debit notes">
          <thead>
            <tr><th>Number</th><th>Date</th><th>Kind</th><th>Vendor</th><th>Reason</th><th className="num">Amount</th><th>Status</th></tr>
          </thead>
          <tbody>
            {data?.items.map((d) => (
              <tr key={d.id}>
                <td><Link to={`${DEBIT_NOTE_ROUTE}/${d.id}`}>{d.number}</Link></td>
                <td>{fmtDate(d.noteDate)}</td><td>{d.kind}</td><td>{d.vendorName}</td><td>{d.reason}</td>
                <td className="num">{inr.format(d.grandTotal)}</td><td><DocPill status={d.status} /></td>
              </tr>
            ))}
          </tbody>
        </table>
        {data && data.items.length === 0 && <p className="hint">No debit notes found.</p>}
        {data && <Pager page={f.page} total={data.total} pageSize={data.pageSize} onPage={(page) => setF({ ...f, page })} />}
      </div>
    </>
  );
}

/** One GRN line (Rejection) or bill line (Rate Difference). quantity '' or 0 leaves it off the note. */
interface Row {
  sourceLineId: string; sourceDocumentId: string; sourceNumber: string; detail: string | null; sku: string; name: string; uom: string | null;
  available: number; amountLeft: number; billedRate: number; discountPercent: number; taxRate: number; quantity: string; rate: string;
}

/**
 * A draft's own lines first, then every other line of the vendor the kind can use. A new note opened from a GRN or bill
 * fills in only that document: the whole rejected quantity at the PO rate, or the billed quantity with the difference to enter.
 */
function rowsFor(lines: DebitableLine[], note: DebitNote | null, kind: DebitNoteKind, sourceId: string | null): Row[] {
  const byId = new Map(lines.map((l) => [l.sourceLineId, l]));
  const own: Row[] = note?.lines.map((l) => {
    const d = byId.get(l.sourceLineId);
    return {
      sourceLineId: l.sourceLineId, sourceDocumentId: l.sourceDocumentId, sourceNumber: l.sourceNumber, detail: d?.detail ?? null,
      sku: l.sku, name: l.productName, uom: l.uom, available: d?.available ?? l.quantity, amountLeft: d?.amountLeft ?? 0,
      billedRate: d?.rate ?? l.rate, discountPercent: l.discountPercent, taxRate: l.taxRate, quantity: String(l.quantity), rate: String(l.rate),
    };
  }) ?? [];
  const onNote = new Set(own.map((r) => r.sourceLineId));
  const rest = lines.filter((l) => !onNote.has(l.sourceLineId)).map((l): Row => {
    const prefill = !note && (!sourceId || sourceId === l.sourceDocumentId);
    return {
      sourceLineId: l.sourceLineId, sourceDocumentId: l.sourceDocumentId, sourceNumber: l.sourceNumber, detail: l.detail, sku: l.sku,
      name: l.productName, uom: l.uom, available: l.available, amountLeft: l.amountLeft, billedRate: l.rate,
      discountPercent: kind === 'Rejection' ? l.discountPercent : 0, taxRate: l.taxRate,
      quantity: prefill && (kind === 'Rejection' || sourceId) ? String(l.available) : '',
      rate: kind === 'Rejection' ? String(l.rate) : '',
    };
  });
  return [...own, ...rest];
}

/** /purchase/debit-notes/new[?kind=&vendorId=&grnId=|billId=] and /:id. */
export function DebitNotePage() {
  const { id } = useParams();
  const [params] = useSearchParams();
  const isNew = !id || id === 'new';
  const navigate = useNavigate();
  const { can } = usePermissions();
  const [vendors, setVendors] = useState<Vendor[]>([]);
  const [note, setNote] = useState<DebitNote | null>(null);
  const [rows, setRows] = useState<Row[]>([]);
  const startKind = (KINDS as string[]).includes(params.get('kind') ?? '') ? params.get('kind') as DebitNoteKind : 'Rejection';
  const [form, setForm] = useState({ kind: startKind, vendorId: params.get('vendorId') ?? '', noteDate: today(), reason: '', remarks: '' });
  const { busy, error, setError, notice, act } = useDocAction();
  const sourceId = params.get('grnId') ?? params.get('billId');

  const editable = isNew ? can(PAGE, 'write') : note?.status === 'Draft' && can(PAGE, 'update');
  const rejection = form.kind === 'Rejection';

  useEffect(() => {
    if (!editable) return;
    let alive = true;
    api.lookupVendors().then((v) => alive && setVendors(v)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [editable, setError]);

  const fill = useCallback((d: DebitNote) => {
    setNote(d);
    setForm({ kind: d.kind, vendorId: d.vendorId, noteDate: d.noteDate, reason: d.reason, remarks: d.remarks ?? '' });
  }, []);
  useEffect(() => { if (!isNew) api.debitNote(id!).then(fill).catch((e) => setError(errorText(e))); }, [id, isNew, fill, setError]);

  useEffect(() => {
    if (!editable || !form.vendorId) { setRows([]); return; }
    let alive = true;
    api.debitableLines(form.vendorId, form.kind).then((l) => alive && setRows(rowsFor(l, note, form.kind, sourceId)))
      .catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [editable, form.vendorId, form.kind, note, sourceId, setError]);

  const n = (s: string) => Number(s) || 0;
  const chosen = rows.filter((r) => n(r.quantity) > 0);
  const t = poTotals(chosen.map((r) => ({ quantity: r.quantity, rate: r.rate, discountPercent: String(r.discountPercent), taxRate: String(r.taxRate) })),
    { freight: 0, pf: 0, insurance: 0, other: 0 });
  const lineAmount = (r: Row) => r2(r2(n(r.quantity) * n(r.rate)) * (100 - r.discountPercent) / 100);

  const payload = (): UpsertDebitNote => ({
    vendorId: form.vendorId, kind: form.kind, noteDate: form.noteDate || null, reason: form.reason.trim(), remarks: form.remarks.trim() || null,
    lines: chosen.map((r) => ({ sourceLineId: r.sourceLineId, quantity: n(r.quantity), rate: n(r.rate) })),
  });

  async function save(e: FormEvent) {
    e.preventDefault();
    if (chosen.length === 0) { setError('Enter a quantity for at least one line.'); return; }
    const noRate = chosen.find((r) => n(r.rate) <= 0);
    if (noRate) { setError(`${noRate.sku}: enter the ${rejection ? 'rate' : 'difference per unit'}.`); return; }
    await act('Draft saved. Submit it to raise the debit.',
      () => (isNew ? api.createDebitNote(payload()) : api.updateDebitNote(note!.id, payload())), (saved) => {
        fill(saved);
        if (isNew) navigate(`${DEBIT_NOTE_ROUTE}/${saved.id}`, { replace: true });
      });
  }
  const setRow = (i: number, patch: Partial<Row>) => setRows(rows.map((r, j) => (j === i ? { ...r, ...patch } : r)));
  const half = (v: number) => r2(v / 2);
  const sourceLink = (docId: string, number: string) => (rejection
    ? (can('goods-receipts', 'read') ? <Link to={`${GRN_ROUTE}/${docId}`}>{number}</Link> : number)
    : (can('purchase-bills', 'read') ? <Link to={`${BILL_ROUTE}/${docId}`}>{number}</Link> : number));
  const vendor = vendors.find((v) => v.id === form.vendorId);
  const shown = note && !editable ? { sub: note.subTotal, tax: note.taxTotal, roundOff: note.roundOff, grand: note.grandTotal } : t;

  return (
    <>
      <p className="crumbs"><Link to={DEBIT_NOTE_ROUTE}>Debit notes</Link> › {isNew ? 'New' : note?.number ?? '…'}</p>
      <div className="page-head">
        <h1>{isNew ? 'New debit note' : note?.number ?? 'Debit note'} {note && <DocPill status={note.status} />}</h1>
        {note && (
          <div className="row-actions">
            {note.status === 'Draft' && can(PAGE, 'update') && (
              <button disabled={busy} onClick={() => act('Submitted. The vendor is debited.', () => api.submitDebitNote(note.id), fill)}>Submit</button>
            )}
            {note.status === 'Draft' && can(PAGE, 'delete') && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Delete draft ${note.number}?`)
                && act('Deleted.', () => api.deleteDebitNote(note.id), () => navigate(DEBIT_NOTE_ROUTE))}>Delete draft</button>
            )}
            {note.status === 'Submitted' && can(PAGE, 'delete') && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Cancel ${note.number}?`)
                && act('Cancelled. The debit is withdrawn.', () => api.cancelDebitNote(note.id), fill)}>Cancel note</button>
            )}
          </div>
        )}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      {notice && <p role="status" className="ok">{notice}</p>}

      <form className="card" onSubmit={save} aria-label="Debit note">
        <fieldset disabled={!editable || busy} className="form-grid">
          <label>Kind
            {editable && isNew ? (
              <select aria-label="Kind" value={form.kind} onChange={(e) => setForm({ ...form, kind: e.target.value as DebitNoteKind })}>
                {KINDS.map((k) => <option key={k}>{k}</option>)}
              </select>
            ) : <span>{form.kind}</span>}
            <span className="hint">{rejection ? 'Rejected material goes back to the vendor.' : 'The vendor billed more than agreed.'}</span>
          </label>
          <label>Vendor
            {editable && isNew ? (
              <select aria-label="Vendor" required value={form.vendorId} onChange={(e) => setForm({ ...form, vendorId: e.target.value })}>
                <option value="">Choose…</option>
                {vendors.map((v) => <option key={v.id} value={v.id}>{v.name}</option>)}
              </select>
            ) : <span>{note?.vendorName ?? vendor?.name ?? '—'}</span>}
            {(note?.vendorTaxId ?? vendor?.taxId) && <span className="hint">GSTIN {note?.vendorTaxId ?? vendor?.taxId}</span>}
          </label>
          <label>Date<input type="date" required max={today()} value={form.noteDate} onChange={(e) => setForm({ ...form, noteDate: e.target.value })} /></label>
          <label className="span-all">Reason<input required minLength={3} maxLength={200} value={form.reason}
            placeholder={rejection ? 'e.g. Rejected at incoming inspection: dents' : 'e.g. Billed above the P.O. rate'}
            onChange={(e) => setForm({ ...form, reason: e.target.value })} /></label>
        </fieldset>

        <div className="table-wrap">
          <table aria-label="Lines" className="lines">
            <thead>
              <tr><th>{rejection ? 'GRN' : 'Bill'}</th><th>Item</th>
                <th className="num">{rejection ? 'Rejected, not returned' : 'Billed'}</th><th className="num">Quantity</th>
                <th className="num">{rejection ? 'Rate' : 'Difference / unit'}</th><th className="num">Disc %</th><th className="num">GST %</th>
                <th className="num">Amount</th></tr>
            </thead>
            <tbody>
              {editable ? rows.map((r, i) => (
                <tr key={r.sourceLineId}>
                  <td>{sourceLink(r.sourceDocumentId, r.sourceNumber)}{r.detail && <span className="hint"> · {r.detail}</span>}</td>
                  <td>{r.sku} · {r.name}</td>
                  <td className="num">{num.format(r.available)} {r.uom ?? ''}
                    {!rejection && <span className="hint">at {inr.format(r.billedRate)}; {inr.format(r.amountLeft)} left</span>}</td>
                  <td className="num"><input aria-label={`Quantity ${r.sku} ${r.sourceNumber}`} type="number" min={0} max={r.available} step={1}
                    value={r.quantity} onChange={(e) => setRow(i, { quantity: e.target.value })} /></td>
                  <td className="num"><input aria-label={`${rejection ? 'Rate' : 'Difference'} ${r.sku} ${r.sourceNumber}`} type="number" min={0}
                    max={rejection ? undefined : r.billedRate} step="0.01" value={r.rate} onChange={(e) => setRow(i, { rate: e.target.value })} /></td>
                  <td className="num">{r.discountPercent}</td><td className="num">{r.taxRate}</td>
                  <td className="num">{inr.format(n(r.quantity) > 0 ? lineAmount(r) : 0)}</td>
                </tr>
              )) : note?.lines.map((l) => (
                <tr key={l.id}>
                  <td>{sourceLink(l.sourceDocumentId, l.sourceNumber)}</td><td>{l.sku} · {l.productName}</td><td className="num">—</td>
                  <td className="num">{num.format(l.quantity)} {l.uom ?? ''}</td><td className="num">{inr.format(l.rate)}</td>
                  <td className="num">{l.discountPercent}</td><td className="num">{l.taxRate}</td><td className="num">{inr.format(l.amount)}</td>
                </tr>
              ))}
            </tbody>
          </table>
          {editable && form.vendorId && rows.length === 0 && (
            <p className="hint">{rejection ? 'No rejected material of this vendor is waiting to go back.' : 'This vendor has no submitted bill left to debit.'}</p>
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
            <tr className="grand"><th>Total debit</th><td className="num">{inr.format(shown.grand)}</td></tr>
          </tbody>
        </table>
        {note && !editable && <p className="hint">{note.amountInWords}</p>}

        {editable && (
          <div className="actions">
            <button disabled={busy || !form.vendorId}>{busy ? 'Saving…' : 'Save draft'}</button>
            <span className="hint">{rejection ? 'No stock moves: rejected material never went into stores.' : 'GST follows the bill line.'}</span>
          </div>
        )}
      </form>
    </>
  );
}
