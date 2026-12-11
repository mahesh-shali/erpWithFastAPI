import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import {
  api, type DocumentLink, type GoodsReceipt, type GoodsReceiptSummary, type PagedResult, type PurchaseOrder, type UpsertGoodsReceipt,
} from '../../api/client';
import { usePermissions } from '../../auth/PermissionsContext';
import { errorText, fmtDate, inr, num, today } from '../inventory/format';
import { DocPill, Pager, useDocAction } from '../sales/shared';
import { BILL_ROUTE, DEBIT_NOTE_ROUTE, GRN_ROUTE, INSPECTION_ROUTE, PURCHASE_ORDER_ROUTE, SCN_ROUTE } from './routes';

const PAGE = 'goods-receipts';

/** Purchase & Subcontract › Goods Receipt › Goods Receipt Notes: material that arrived against authorized orders. */
export function GoodsReceiptsPage() {
  const { can } = usePermissions();
  const [f, setF] = useState({ status: '', search: '', page: 1 });
  const [search, setSearch] = useState('');
  const [data, setData] = useState<PagedResult<GoodsReceiptSummary> | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => { const t = setTimeout(() => setF((x) => (x.search === search ? x : { ...x, search, page: 1 })), 300); return () => clearTimeout(t); }, [search]);
  useEffect(() => {
    let alive = true;
    api.goodsReceipts(f).then((d) => alive && setData(d)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [f]);

  return (
    <>
      <div className="page-head">
        <h1>Goods received notes</h1>
        {can(PAGE, 'write') && <Link className="button" to={`${GRN_ROUTE}/new`}>New GRN</Link>}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      <div className="card toolbar">
        <label>Status
          <select aria-label="Status" value={f.status} onChange={(e) => setF({ ...f, status: e.target.value, page: 1 })}>
            <option value="">All</option><option>Draft</option><option>Submitted</option><option>Cancelled</option>
          </select>
        </label>
        <label className="grow">Search<input type="search" placeholder="GRN or P.O. number, vendor or their DC / invoice no." value={search}
          onChange={(e) => setSearch(e.target.value)} /></label>
      </div>
      <div className="card table-wrap">
        <table aria-label="Goods received notes">
          <thead>
            <tr><th>Number</th><th>Date</th><th>Purchase order</th><th>Vendor</th><th>Vendor DC / invoice</th>
              <th className="num">Lines</th><th className="num">Quantity</th><th>Status</th><th>Inspection</th></tr>
          </thead>
          <tbody>
            {data?.items.map((g) => (
              <tr key={g.id}>
                <td><Link to={`${GRN_ROUTE}/${g.id}`}>{g.number}</Link></td>
                <td>{fmtDate(g.grnDate)}</td><td>{g.poNumber}</td><td>{g.vendorName}</td><td>{g.vendorDocNo ?? '—'}</td>
                <td className="num">{g.lineCount}</td><td className="num">{num.format(g.totalQty)}</td><td><DocPill status={g.status} /></td>
                <td>{g.status === 'Submitted' ? <DocPill status={g.inspectionStatus} /> : '—'}</td>
              </tr>
            ))}
          </tbody>
        </table>
        {data && data.items.length === 0 && <p className="hint">No goods received notes found.</p>}
        {data && <Pager page={f.page} total={data.total} pageSize={data.pageSize} onPage={(page) => setF({ ...f, page })} />}
      </div>
    </>
  );
}

/** One row per order line still pending (or already on this draft). receive = '' or 0 leaves the line out. */
interface Row { purchaseOrderLineId: string; sku: string; name: string; uom: string | null; ordered: number; received: number; pending: number; receive: string; remarks: string }

function rowsFor(po: PurchaseOrder, grn: GoodsReceipt | null): Row[] {
  const onGrn = new Map(grn?.lines.map((l) => [l.purchaseOrderLineId, l]) ?? []);
  return po.lines.filter((l) => l.pending > 0 || onGrn.has(l.id)).map((l) => ({
    purchaseOrderLineId: l.id, sku: l.sku, name: l.productName, uom: l.uom, ordered: l.quantity, received: l.receivedQty, pending: l.pending,
    // A new GRN expects everything that is pending; a draft keeps what was entered.
    receive: grn ? String(onGrn.get(l.id)?.quantity ?? '') : String(l.pending), remarks: onGrn.get(l.id)?.remarks ?? '',
  }));
}

/** /purchase/grn/new[?poId=] and /:id: receive against an order; submit to raise its received quantities. */
export function GoodsReceiptPage() {
  const { id } = useParams();
  const [params] = useSearchParams();
  const isNew = !id || id === 'new';
  const navigate = useNavigate();
  const { can } = usePermissions();
  const [orders, setOrders] = useState<DocumentLink[]>([]);
  const [grn, setGrn] = useState<GoodsReceipt | null>(null);
  const [po, setPo] = useState<PurchaseOrder | null>(null);
  const [rows, setRows] = useState<Row[]>([]);
  const [form, setForm] = useState({ purchaseOrderId: params.get('poId') ?? '', grnDate: today(), vendorDocNo: '', vendorDocDate: '', vehicleNo: '', remarks: '' });
  const { busy, error, setError, notice, act } = useDocAction();

  const editable = isNew ? can(PAGE, 'write') : grn?.status === 'Draft' && can(PAGE, 'update');
  const inspected = grn?.status !== 'Draft' && grn?.inspectionStatus === 'Inspected';
  const toCredit = inspected && grn?.status === 'Submitted' && grn.lines.some((l) => l.acceptedQty > l.creditedQty);
  const toBill = inspected && grn?.status === 'Submitted' && grn.lines.some((l) => l.acceptedQty > l.billedQty);
  const toReturn = inspected && grn?.status === 'Submitted' && grn.lines.some((l) => l.rejectedQty > l.returnedQty);

  useEffect(() => {
    if (!editable) return;
    let alive = true;
    api.openPurchaseOrders().then((o) => alive && setOrders(o)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [editable, setError]);

  const fill = useCallback((g: GoodsReceipt) => {
    setGrn(g);
    setForm({ purchaseOrderId: g.purchaseOrderId, grnDate: g.grnDate, vendorDocNo: g.vendorDocNo ?? '', vendorDocDate: g.vendorDocDate ?? '',
      vehicleNo: g.vehicleNo ?? '', remarks: g.remarks ?? '' });
  }, []);
  useEffect(() => { if (!isNew) api.goodsReceipt(id!).then(fill).catch((e) => setError(errorText(e))); }, [id, isNew, fill, setError]);

  // The order's lines: what is pending now (refetched whenever the chosen order or the saved GRN changes).
  useEffect(() => {
    if (!form.purchaseOrderId) { setPo(null); setRows([]); return; }
    let alive = true;
    api.purchaseOrder(form.purchaseOrderId).then((p) => { if (alive) { setPo(p); setRows(rowsFor(p, grn)); } })
      .catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [form.purchaseOrderId, grn, setError]);

  const payload = (): UpsertGoodsReceipt => ({
    purchaseOrderId: form.purchaseOrderId, grnDate: form.grnDate || null, vendorDocNo: form.vendorDocNo.trim() || null,
    vendorDocDate: form.vendorDocDate || null, vehicleNo: form.vehicleNo.trim() || null, remarks: form.remarks.trim() || null,
    lines: rows.filter((r) => Number(r.receive) > 0)
      .map((r) => ({ purchaseOrderLineId: r.purchaseOrderLineId, quantity: Number(r.receive), remarks: r.remarks.trim() || null })),
  });
  const receiving = rows.reduce((s, r) => s + (Number(r.receive) || 0), 0);

  async function save(e: FormEvent) {
    e.preventDefault();
    if (payload().lines.length === 0) { setError('Enter a quantity for at least one item.'); return; }
    await act('Draft saved. Submit it to record the receipt on the order.',
      () => (isNew ? api.createGoodsReceipt(payload()) : api.updateGoodsReceipt(grn!.id, payload())), (saved) => {
        fill(saved);
        if (isNew) navigate(`${GRN_ROUTE}/${saved.id}`, { replace: true });
      });
  }
  const setRow = (i: number, patch: Partial<Row>) => setRows(rows.map((r, j) => (j === i ? { ...r, ...patch } : r)));
  const orderLabel = (o: DocumentLink) => `${o.number} · ${o.detail ?? ''} · ${fmtDate(o.date)}`;

  return (
    <>
      <p className="crumbs"><Link to={GRN_ROUTE}>Goods received notes</Link> › {isNew ? 'New' : grn?.number ?? '…'}</p>
      <div className="page-head">
        <h1>{isNew ? 'New goods received note' : grn?.number ?? 'Goods received note'} {grn && <DocPill status={grn.status} />}</h1>
        {grn && (
          <div className="row-actions">
            {grn.status === 'Draft' && can(PAGE, 'update') && (
              <button disabled={busy} onClick={() => act('Submitted. The quantities are recorded as received on the order.',
                () => api.submitGoodsReceipt(grn.id), fill)}>Submit</button>
            )}
            {grn.status === 'Draft' && can(PAGE, 'delete') && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Delete draft ${grn.number}?`)
                && act('Deleted.', () => api.deleteGoodsReceipt(grn.id), () => navigate(GRN_ROUTE))}>Delete draft</button>
            )}
            {grn.status === 'Submitted' && can('incoming-inspection', 'read') && (
              <Link className="button" to={`${INSPECTION_ROUTE}/${grn.id}`}>{inspected ? 'Inspection' : 'Inspect'}</Link>
            )}
            {toCredit && can('store-credit-notes', 'write') && (
              <Link className="button" to={`${SCN_ROUTE}/new?grnId=${grn.id}`}>Credit to store</Link>
            )}
            {toBill && can('purchase-bills', 'write') && (
              <Link className="button" to={`${BILL_ROUTE}/new?vendorId=${grn.vendorId}&grnId=${grn.id}`}>Make bill</Link>
            )}
            {toReturn && can('debit-notes', 'write') && (
              <Link className="button" to={`${DEBIT_NOTE_ROUTE}/new?kind=Rejection&vendorId=${grn.vendorId}&grnId=${grn.id}`}>Return rejected</Link>
            )}
            {grn.status === 'Submitted' && can(PAGE, 'delete') && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Cancel ${grn.number}? Its quantities go back to pending on the order.`)
                && act('Cancelled. The order shows these quantities as pending again.', () => api.cancelGoodsReceipt(grn.id), fill)}>Cancel GRN</button>
            )}
          </div>
        )}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      {notice && <p role="status" className="ok">{notice}</p>}

      <form className="card" onSubmit={save} aria-label="Goods received note">
        <fieldset disabled={!editable || busy} className="form-grid">
          <label>Purchase order
            {editable && isNew ? (
              <select aria-label="Purchase order" required value={form.purchaseOrderId} onChange={(e) => setForm({ ...form, purchaseOrderId: e.target.value })}>
                <option value="">Choose an authorized order…</option>
                {orders.map((o) => <option key={o.id} value={o.id}>{orderLabel(o)}</option>)}
                {form.purchaseOrderId && !orders.some((o) => o.id === form.purchaseOrderId) && po && <option value={po.id}>{po.number}</option>}
              </select>
            ) : (
              <span>{grn ? <Link to={`${PURCHASE_ORDER_ROUTE}/${grn.purchaseOrderId}`}>{grn.poNumber}</Link> : '—'}</span>
            )}
            {(po || grn) && <span className="hint">{po?.vendorName ?? grn?.vendorName} · {po?.poType ?? grn?.poType}</span>}
          </label>
          <label>GRN date<input type="date" required max={today()} min={po?.poDate} value={form.grnDate} onChange={(e) => setForm({ ...form, grnDate: e.target.value })} /></label>
          <label>Vendor DC / invoice no.<input maxLength={50} value={form.vendorDocNo} onChange={(e) => setForm({ ...form, vendorDocNo: e.target.value })} /></label>
          <label>Vendor document date<input type="date" max={form.grnDate} value={form.vendorDocDate}
            onChange={(e) => setForm({ ...form, vendorDocDate: e.target.value })} /></label>
          <label>Vehicle no.<input maxLength={20} value={form.vehicleNo} onChange={(e) => setForm({ ...form, vehicleNo: e.target.value })} /></label>
        </fieldset>

        <div className="table-wrap">
          <table aria-label="Items" className="lines">
            <thead>
              <tr><th>#</th><th>Item</th><th className="num">Ordered</th><th className="num">Received before</th>
                <th className="num">Pending</th><th className="num">{editable ? 'Receiving now' : 'Received'}</th>
                {inspected && <><th className="num">Accepted</th><th className="num">Rejected</th><th className="num">In stores</th><th className="num">Billed</th><th className="num">Returned</th></>}
                <th>Remarks</th></tr>
            </thead>
            <tbody>
              {editable ? rows.map((r, i) => (
                <tr key={r.purchaseOrderLineId}>
                  <td>{i + 1}</td><td>{r.sku} · {r.name}</td>
                  <td className="num">{num.format(r.ordered)} {r.uom ?? ''}</td><td className="num">{num.format(r.received)}</td>
                  <td className="num">{num.format(r.pending)}</td>
                  <td className="num"><input aria-label={`Receive ${r.sku}`} type="number" min={0} max={r.pending} step={1} value={r.receive}
                    onChange={(e) => setRow(i, { receive: e.target.value })} /></td>
                  <td><input aria-label={`Remarks ${r.sku}`} maxLength={200} value={r.remarks} onChange={(e) => setRow(i, { remarks: e.target.value })} /></td>
                </tr>
              )) : grn?.lines.map((l) => (
                <tr key={l.id}>
                  <td>{l.lineNo}</td><td>{l.sku} · {l.productName}</td>
                  <td className="num">{num.format(l.orderedQty)} {l.uom ?? ''}</td><td className="num">{num.format(l.receivedOnPo)}</td>
                  <td className="num">{num.format(l.pendingOnPo)}</td><td className="num">{num.format(l.quantity)}</td>
                  {inspected && <>
                    <td className="num">{num.format(l.acceptedQty)}</td>
                    <td className="num" title={l.rejectionReason ?? undefined}>{num.format(l.rejectedQty)}{l.rejectionReason ? ` · ${l.rejectionReason}` : ''}</td>
                    <td className="num">{num.format(l.creditedQty)}</td>
                    <td className="num">{num.format(l.billedQty)}</td>
                    <td className="num">{num.format(l.returnedQty)}</td>
                  </>}
                  <td>{l.remarks ?? '—'}</td>
                </tr>
              ))}
            </tbody>
            <tfoot>
              <tr><td colSpan={5}>{editable ? 'Total receiving' : 'Total received'}</td>
                <td className="num">{num.format(editable ? receiving : grn?.totalQty ?? 0)}</td>{inspected && <td colSpan={5} />}<td /></tr>
            </tfoot>
          </table>
          {editable && form.purchaseOrderId && rows.length === 0 && <p className="hint">Nothing is pending on this order.</p>}
        </div>

        <fieldset disabled={!editable || busy} className="form-grid">
          <label className="span-all">Remarks<input maxLength={500} value={form.remarks} onChange={(e) => setForm({ ...form, remarks: e.target.value })} /></label>
        </fieldset>
        {editable && (
          <div className="actions">
            <button disabled={busy || !form.purchaseOrderId}>{busy ? 'Saving…' : 'Save draft'}</button>
            <span className="hint">Stock goes in later, with the Store Credit Note after inspection.</span>
          </div>
        )}
      </form>

      {grn && grn.bills.length > 0 && (
        <section className="card">
          <h2>Purchase bills</h2>
          <ul className="doc-links">
            {grn.bills.map((b) => (
              <li key={b.id}>
                {can('purchase-bills', 'read') ? <Link to={`${BILL_ROUTE}/${b.id}`}>{b.number}</Link> : b.number} · {fmtDate(b.date)}
                {' '}· vendor invoice {b.detail} · {inr.format(b.amount)} · <DocPill status={b.status} />
              </li>
            ))}
          </ul>
        </section>
      )}

      {grn && grn.debitNotes.length > 0 && (
        <section className="card">
          <h2>Debit notes (returned to vendor)</h2>
          <ul className="doc-links">
            {grn.debitNotes.map((d) => (
              <li key={d.id}>
                {can('debit-notes', 'read') ? <Link to={`${DEBIT_NOTE_ROUTE}/${d.id}`}>{d.number}</Link> : d.number} · {fmtDate(d.date)}
                {' '}· {d.detail} · {inr.format(d.amount)} · <DocPill status={d.status} />
              </li>
            ))}
          </ul>
        </section>
      )}

      {grn && grn.creditNotes.length > 0 && (
        <section className="card">
          <h2>Store credit notes</h2>
          <ul className="doc-links">
            {grn.creditNotes.map((n) => (
              <li key={n.id}>
                {can('store-credit-notes', 'read') ? <Link to={`${SCN_ROUTE}/${n.id}`}>{n.number}</Link> : n.number} · {fmtDate(n.date)} · {n.detail}
                {' '}· <DocPill status={n.status} />
              </li>
            ))}
          </ul>
        </section>
      )}
    </>
  );
}
