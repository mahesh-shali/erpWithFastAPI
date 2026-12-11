import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import {
  api, type CreditableLine, type CreditableReceipt, type PagedResult, type StoreCreditNote, type StoreCreditNoteSummary,
  type UpsertStoreCreditNote,
} from '../../api/client';
import { usePermissions } from '../../auth/PermissionsContext';
import { errorText, fmtDate, inr, num, rate, today } from '../inventory/format';
import { DocPill, Pager, useDocAction, useSalesLookups } from '../sales/shared';
import { GRN_ROUTE, INSPECTION_ROUTE, SCN_ROUTE } from './routes';

const PAGE = 'store-credit-notes';

/** Purchase & Subcontract › Goods Receipt › Store Credit Notes: accepted material taken into stores. */
export function StoreCreditNotesPage() {
  const { can } = usePermissions();
  const [f, setF] = useState({ status: '', search: '', page: 1 });
  const [search, setSearch] = useState('');
  const [data, setData] = useState<PagedResult<StoreCreditNoteSummary> | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => { const t = setTimeout(() => setF((x) => (x.search === search ? x : { ...x, search, page: 1 })), 300); return () => clearTimeout(t); }, [search]);
  useEffect(() => {
    let alive = true;
    api.storeCreditNotes(f).then((d) => alive && setData(d)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [f]);

  return (
    <>
      <div className="page-head">
        <h1>Store credit notes</h1>
        {can(PAGE, 'write') && <Link className="button" to={`${SCN_ROUTE}/new`}>New store credit note</Link>}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      <div className="card toolbar">
        <label>Status
          <select aria-label="Status" value={f.status} onChange={(e) => setF({ ...f, status: e.target.value, page: 1 })}>
            <option value="">All</option><option>Draft</option><option>Submitted</option><option>Cancelled</option>
          </select>
        </label>
        <label className="grow">Search<input type="search" placeholder="SCN or GRN number, vendor or store" value={search}
          onChange={(e) => setSearch(e.target.value)} /></label>
      </div>
      <div className="card table-wrap">
        <table aria-label="Store credit notes">
          <thead>
            <tr><th>Number</th><th>Date</th><th>GRN</th><th>Vendor</th><th>Store</th>
              <th className="num">Quantity</th><th className="num">Value</th><th>Status</th></tr>
          </thead>
          <tbody>
            {data?.items.map((s) => (
              <tr key={s.id}>
                <td><Link to={`${SCN_ROUTE}/${s.id}`}>{s.number}</Link></td>
                <td>{fmtDate(s.scnDate)}</td><td>{s.grnNumber}</td><td>{s.vendorName}</td><td>{s.storeName}</td>
                <td className="num">{num.format(s.totalQty)}</td><td className="num">{inr.format(s.totalValue)}</td><td><DocPill status={s.status} /></td>
              </tr>
            ))}
          </tbody>
        </table>
        {data && data.items.length === 0 && <p className="hint">No store credit notes found.</p>}
        {data && <Pager page={f.page} total={data.total} pageSize={data.pageSize} onPage={(page) => setF({ ...f, page })} />}
      </div>
    </>
  );
}

/** One row per GRN line with accepted quantity still to credit (or already on this draft). qty = '' or 0 leaves it out. */
interface Row { goodsReceiptLineId: string; sku: string; name: string; uom: string | null; accepted: number; credited: number; pending: number; rate: number; qty: string }

function rowsFor(lines: CreditableLine[], scn: StoreCreditNote | null): Row[] {
  const onScn = new Map(scn?.lines.map((l) => [l.goodsReceiptLineId, l]) ?? []);
  return lines.filter((l) => l.pendingQty > 0 || onScn.has(l.goodsReceiptLineId)).map((l) => ({
    goodsReceiptLineId: l.goodsReceiptLineId, sku: l.sku, name: l.productName, uom: l.uom, accepted: l.acceptedQty,
    credited: l.creditedQty, pending: l.pendingQty, rate: l.rate,
    // A new note takes everything accepted and not yet in; a draft keeps what was entered.
    qty: scn ? String(onScn.get(l.goodsReceiptLineId)?.quantity ?? '') : String(l.pendingQty),
  }));
}

const r2 = (v: number) => Math.round(v * 100) / 100;

/** /purchase/store-credit-notes/new[?grnId=] and /:id: accepted material of an inspected GRN into a store. */
export function StoreCreditNotePage() {
  const { id } = useParams();
  const [params] = useSearchParams();
  const isNew = !id || id === 'new';
  const navigate = useNavigate();
  const { can } = usePermissions();
  const [scn, setScn] = useState<StoreCreditNote | null>(null);
  const [receipts, setReceipts] = useState<CreditableReceipt[]>([]);
  const [rows, setRows] = useState<Row[]>([]);
  const [form, setForm] = useState({ goodsReceiptId: params.get('grnId') ?? '', storeId: '', scnDate: today(), remarks: '' });
  const { busy, error, setError, notice, act } = useDocAction();

  const editable = isNew ? can(PAGE, 'write') : scn?.status === 'Draft' && can(PAGE, 'update');
  const { stores, lookupError } = useSalesLookups({ stores: !!editable });

  useEffect(() => {
    if (!editable) return;
    let alive = true;
    api.creditableReceipts().then((r) => alive && setReceipts(r)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [editable, setError]);
  // A new note goes to the default store unless another is chosen.
  useEffect(() => {
    if (isNew && !form.storeId && stores.length) setForm((x) => ({ ...x, storeId: (stores.find((s) => s.isDefault) ?? stores[0]).id }));
  }, [isNew, stores, form.storeId]);

  const fill = useCallback((s: StoreCreditNote) => {
    setScn(s);
    setForm({ goodsReceiptId: s.goodsReceiptId, storeId: s.storeId, scnDate: s.scnDate, remarks: s.remarks ?? '' });
  }, []);
  useEffect(() => { if (!isNew) api.storeCreditNote(id!).then(fill).catch((e) => setError(errorText(e))); }, [id, isNew, fill, setError]);

  // What the chosen GRN still has to credit (refetched when the GRN or the saved note changes).
  useEffect(() => {
    if (!editable || !form.goodsReceiptId) { setRows([]); return; }
    let alive = true;
    api.creditableLines(form.goodsReceiptId).then((l) => alive && setRows(rowsFor(l, scn))).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [editable, form.goodsReceiptId, scn, setError]);

  const payload = (): UpsertStoreCreditNote => ({
    goodsReceiptId: form.goodsReceiptId, storeId: form.storeId, scnDate: form.scnDate || null, remarks: form.remarks.trim() || null,
    lines: rows.filter((r) => Number(r.qty) > 0).map((r) => ({ goodsReceiptLineId: r.goodsReceiptLineId, quantity: Number(r.qty) })),
  });
  const total = rows.reduce((s, r) => s + r2((Number(r.qty) || 0) * r.rate), 0);
  const totalQty = rows.reduce((s, r) => s + (Number(r.qty) || 0), 0);

  async function save(e: FormEvent) {
    e.preventDefault();
    if (payload().lines.length === 0) { setError('Enter a quantity for at least one item.'); return; }
    await act('Draft saved. Submit it to take the items into stock.',
      () => (isNew ? api.createStoreCreditNote(payload()) : api.updateStoreCreditNote(scn!.id, payload())), (saved) => {
        fill(saved);
        if (isNew) navigate(`${SCN_ROUTE}/${saved.id}`, { replace: true });
      });
  }
  const setRow = (i: number, patch: Partial<Row>) => setRows(rows.map((r, j) => (j === i ? { ...r, ...patch } : r)));
  const chosen = receipts.find((r) => r.id === form.goodsReceiptId);

  return (
    <>
      <p className="crumbs"><Link to={SCN_ROUTE}>Store credit notes</Link> › {isNew ? 'New' : scn?.number ?? '…'}</p>
      <div className="page-head">
        <h1>{isNew ? 'New store credit note' : scn?.number ?? 'Store credit note'} {scn && <DocPill status={scn.status} />}</h1>
        {scn && (
          <div className="row-actions">
            {scn.status === 'Draft' && can(PAGE, 'update') && (
              <button disabled={busy} onClick={() => act('Submitted. The items are in stock.', () => api.submitStoreCreditNote(scn.id), fill)}>Submit</button>
            )}
            {scn.status === 'Draft' && can(PAGE, 'delete') && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Delete draft ${scn.number}?`)
                && act('Deleted.', () => api.deleteStoreCreditNote(scn.id), () => navigate(SCN_ROUTE))}>Delete draft</button>
            )}
            {scn.status === 'Submitted' && can(PAGE, 'delete') && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Cancel ${scn.number}? The items go back out of stock.`)
                && act('Cancelled. The items are out of stock again.', () => api.cancelStoreCreditNote(scn.id), fill)}>Cancel note</button>
            )}
          </div>
        )}
      </div>
      {(error || lookupError) && <p role="alert" className="error">{error ?? lookupError}</p>}
      {notice && <p role="status" className="ok">{notice}</p>}

      <form className="card" onSubmit={save} aria-label="Store credit note">
        <fieldset disabled={!editable || busy} className="form-grid">
          <label>Goods received note
            {editable && isNew ? (
              <select aria-label="Goods received note" required value={form.goodsReceiptId} onChange={(e) => setForm({ ...form, goodsReceiptId: e.target.value })}>
                <option value="">Choose an inspected GRN…</option>
                {receipts.map((r) => <option key={r.id} value={r.id}>{`${r.number} · ${r.vendorName} · ${num.format(r.pendingQty)} to credit`}</option>)}
              </select>
            ) : (
              <span>{scn ? (can('goods-receipts', 'read') ? <Link to={`${GRN_ROUTE}/${scn.goodsReceiptId}`}>{scn.grnNumber}</Link> : scn.grnNumber) : '—'}</span>
            )}
            {(chosen || scn) && <span className="hint">{chosen ? `${chosen.vendorName} · P.O. ${chosen.poNumber}` : `${scn!.vendorName} · P.O. ${scn!.poNumber}`}</span>}
          </label>
          <label>Store
            {editable ? (
              <select aria-label="Store" required value={form.storeId} onChange={(e) => setForm({ ...form, storeId: e.target.value })}>
                <option value="">Choose…</option>
                {stores.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
              </select>
            ) : <span>{scn?.storeName ?? '—'}</span>}
          </label>
          <label>Date<input type="date" required max={today()} value={form.scnDate} onChange={(e) => setForm({ ...form, scnDate: e.target.value })} /></label>
        </fieldset>

        <div className="table-wrap">
          <table aria-label="Items" className="lines">
            <thead>
              <tr><th>#</th><th>Item</th><th className="num">Accepted</th><th className="num">Already in</th><th className="num">To credit</th>
                <th className="num">Quantity</th><th className="num">Rate</th><th className="num">Amount</th></tr>
            </thead>
            <tbody>
              {editable ? rows.map((r, i) => (
                <tr key={r.goodsReceiptLineId}>
                  <td>{i + 1}</td><td>{r.sku} · {r.name}</td>
                  <td className="num">{num.format(r.accepted)} {r.uom ?? ''}</td><td className="num">{num.format(r.credited)}</td>
                  <td className="num">{num.format(r.pending)}</td>
                  <td className="num"><input aria-label={`Quantity ${r.sku}`} type="number" min={0} max={r.pending} step={1} value={r.qty}
                    onChange={(e) => setRow(i, { qty: e.target.value })} /></td>
                  <td className="num">{rate.format(r.rate)}</td><td className="num">{inr.format(r2((Number(r.qty) || 0) * r.rate))}</td>
                </tr>
              )) : scn?.lines.map((l) => (
                <tr key={l.id}>
                  <td>{l.lineNo}</td><td>{l.sku} · {l.productName}</td>
                  <td className="num">{num.format(l.acceptedQty)} {l.uom ?? ''}</td><td className="num">{num.format(l.creditedQty)}</td>
                  <td className="num">{num.format(l.pendingQty)}</td><td className="num">{num.format(l.quantity)}</td>
                  <td className="num">{rate.format(l.rate)}</td><td className="num">{inr.format(l.amount)}</td>
                </tr>
              ))}
            </tbody>
            <tfoot>
              <tr><td colSpan={5}>Total</td><td className="num">{num.format(editable ? totalQty : scn?.totalQty ?? 0)}</td><td />
                <td className="num">{inr.format(editable ? total : scn?.totalValue ?? 0)}</td></tr>
            </tfoot>
          </table>
          {editable && form.goodsReceiptId && rows.length === 0 && <p className="hint">Everything accepted on this GRN is already in stores.</p>}
          {editable && isNew && receipts.length === 0 && (
            <p className="hint">No inspected GRN has material waiting. Inspect one first under <Link to={INSPECTION_ROUTE}>Incoming inspection</Link>.</p>
          )}
        </div>

        <fieldset disabled={!editable || busy} className="form-grid">
          <label className="span-all">Remarks<input maxLength={500} value={form.remarks} onChange={(e) => setForm({ ...form, remarks: e.target.value })} /></label>
        </fieldset>
        {editable && (
          <div className="actions">
            <button disabled={busy || !form.goodsReceiptId || !form.storeId}>{busy ? 'Saving…' : 'Save draft'}</button>
            <span className="hint">Rates are the purchase order's, after discount and before tax.</span>
          </div>
        )}
      </form>
    </>
  );
}
