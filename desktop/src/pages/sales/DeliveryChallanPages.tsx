import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import {
  api, type CustomerPo, type DeliveryChallan, type DeliveryChallanSummary, type DocumentLink, type PagedResult, type UpsertDeliveryChallan,
} from '../../api/client';
import { usePermissions } from '../../auth/PermissionsContext';
import { errorText, fmtDate, inr, num, rate, today } from '../inventory/format';
import { DC_ROUTE, DocPill, INVOICE_ROUTE, PO_ROUTE, Pager, useDocAction, useSalesLookups } from './shared';

const PAGE = 'delivery-challans';

/** Sales › Dispatch › Delivery Challans. */
export function DeliveryChallansPage() {
  const { can } = usePermissions();
  const [f, setF] = useState({ status: '', toInvoice: false, search: '', page: 1 });
  const [search, setSearch] = useState('');
  const [data, setData] = useState<PagedResult<DeliveryChallanSummary> | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => { const t = setTimeout(() => setF((x) => (x.search === search ? x : { ...x, search, page: 1 })), 300); return () => clearTimeout(t); }, [search]);
  useEffect(() => {
    let alive = true;
    api.deliveryChallans(f).then((d) => alive && setData(d)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [f]);

  return (
    <>
      <div className="page-head">
        <h1>Delivery challans</h1>
        {can(PAGE, 'write') && <Link className="button" to={`${DC_ROUTE}/new`}>New challan</Link>}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      <div className="card toolbar">
        <label>Status
          <select aria-label="Status" value={f.status} onChange={(e) => setF({ ...f, status: e.target.value, page: 1 })}>
            <option value="">All</option><option>Draft</option><option>Submitted</option><option>Cancelled</option>
          </select>
        </label>
        <label className="check-label"><input type="checkbox" checked={f.toInvoice}
          onChange={(e) => setF({ ...f, toInvoice: e.target.checked, page: 1 })} /> Not yet invoiced</label>
        <label className="grow">Search<input type="search" placeholder="Challan or P.O. number, customer or vehicle" value={search}
          onChange={(e) => setSearch(e.target.value)} /></label>
      </div>
      <div className="card table-wrap">
        <table aria-label="Delivery challans">
          <thead>
            <tr><th>Number</th><th>Date</th><th>P.O.</th><th>Customer</th><th>From store</th>
              <th className="num">Quantity</th><th className="num">To invoice</th><th className="num">Value</th><th>Status</th></tr>
          </thead>
          <tbody>
            {data?.items.map((c) => (
              <tr key={c.id}>
                <td><Link to={`${DC_ROUTE}/${c.id}`}>{c.number}</Link></td>
                <td>{fmtDate(c.challanDate)}</td><td>{c.poNumber}</td><td>{c.customerName}</td><td>{c.storeName}</td>
                <td className="num">{num.format(c.totalQty)}</td>
                <td className="num">{c.status === 'Submitted' ? num.format(c.toInvoice) : '—'}</td>
                <td className="num">{c.status === 'Draft' ? '—' : inr.format(c.totalValue)}</td><td><DocPill status={c.status} /></td>
              </tr>
            ))}
          </tbody>
        </table>
        {data && data.items.length === 0 && <p className="hint">No delivery challans found.</p>}
        {data && <Pager page={f.page} total={data.total} pageSize={data.pageSize} onPage={(page) => setF({ ...f, page })} />}
      </div>
    </>
  );
}

/** One row per P.O. line; qty '' or 0 = not on this challan. */
interface Row { customerPoLineId: string; qty: string }

/** /sales/delivery-challans/new[?poId=] and /:id: goods of a confirmed P.O. leave a store; the invoice follows from it. */
export function DeliveryChallanPage() {
  const { id } = useParams();
  const [params] = useSearchParams();
  const isNew = !id || id === 'new';
  const navigate = useNavigate();
  const { can } = usePermissions();
  const [dc, setDc] = useState<DeliveryChallan | null>(null);
  const [openPos, setOpenPos] = useState<DocumentLink[]>([]);
  const [po, setPo] = useState<CustomerPo | null>(null);
  const [rows, setRows] = useState<Row[]>([]);
  const [form, setForm] = useState({
    customerPoId: params.get('poId') ?? '', storeId: '', challanDate: today(), vehicleNo: '', transporter: '', shippingAddress: '', remarks: '',
  });
  const { busy, error, setError, notice, act } = useDocAction();

  const editable = isNew ? can(PAGE, 'write') : dc?.status === 'Draft' && can(PAGE, 'update');
  const { stores, lookupError } = useSalesLookups({ stores: !!editable });

  useEffect(() => {
    if (!editable || !isNew) return;
    let alive = true;
    api.lookupOpenPos().then((r) => alive && setOpenPos(r)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [editable, isNew, setError]);
  useEffect(() => {
    if (isNew && !form.storeId && stores.length) setForm((x) => ({ ...x, storeId: (stores.find((s) => s.isDefault) ?? stores[0]).id }));
  }, [isNew, stores, form.storeId]);

  const fill = useCallback((c: DeliveryChallan) => {
    setDc(c);
    setForm({ customerPoId: c.customerPoId, storeId: c.storeId, challanDate: c.challanDate, vehicleNo: c.vehicleNo ?? '',
      transporter: c.transporter ?? '', shippingAddress: c.shippingAddress ?? '', remarks: c.remarks ?? '' });
  }, []);
  useEffect(() => { if (!isNew) api.deliveryChallan(id!).then(fill).catch((e) => setError(errorText(e))); }, [id, isNew, fill, setError]);

  // The P.O.'s lines with what is left to dispatch: a new challan offers all of it, a draft keeps its own quantities.
  useEffect(() => {
    if (!editable || !form.customerPoId) { setPo(null); return; }
    let alive = true;
    api.customerPo(form.customerPoId).then((p) => {
      if (!alive) return;
      setPo(p);
      setRows(p.lines.map((l) => {
        const mine = dc?.lines.find((x) => x.customerPoLineId === l.id);
        return { customerPoLineId: l.id, qty: mine ? String(mine.quantity) : isNew && l.toDispatch > 0 ? String(l.toDispatch) : '' };
      }));
    }).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [editable, form.customerPoId, isNew, dc, setError]);

  const payload = (): UpsertDeliveryChallan => ({
    customerPoId: form.customerPoId, storeId: form.storeId, challanDate: form.challanDate || null,
    vehicleNo: form.vehicleNo.trim() || null, transporter: form.transporter.trim() || null,
    shippingAddress: form.shippingAddress.trim() || null, remarks: form.remarks.trim() || null,
    lines: rows.filter((r) => Number(r.qty) > 0).map((r) => ({ customerPoLineId: r.customerPoLineId, quantity: Number(r.qty) })),
  });
  const totalQty = rows.reduce((s, r) => s + (Number(r.qty) || 0), 0);

  async function save(e: FormEvent) {
    e.preventDefault();
    if (payload().lines.length === 0) { setError('Enter a quantity to dispatch on at least one line.'); return; }
    await act('Draft saved. Submit it when the goods leave.',
      () => (isNew ? api.createDeliveryChallan(payload()) : api.updateDeliveryChallan(dc!.id, payload())), (saved) => {
        fill(saved);
        if (isNew) navigate(`${DC_ROUTE}/${saved.id}`, { replace: true });
      });
  }
  const setRow = (i: number, qty: string) => setRows(rows.map((r, j) => (j === i ? { ...r, qty } : r)));
  const chosen = openPos.find((p) => p.id === form.customerPoId);

  return (
    <>
      <p className="crumbs"><Link to={DC_ROUTE}>Delivery challans</Link> › {isNew ? 'New' : dc?.number ?? '…'}</p>
      <div className="page-head">
        <h1>{isNew ? 'New delivery challan' : dc?.number ?? 'Delivery challan'} {dc && <DocPill status={dc.status} />}</h1>
        {dc && (
          <div className="row-actions">
            {dc.status === 'Submitted' && dc.toInvoice > 0 && can('sales-invoices', 'write') && (
              <Link className="button" to={`${INVOICE_ROUTE}/new?dcId=${dc.id}`}>Create invoice</Link>
            )}
            {dc.status === 'Draft' && can(PAGE, 'update') && (
              <button disabled={busy} onClick={() => act('Submitted. The goods are out of stock and on their way.',
                () => api.submitDeliveryChallan(dc.id), fill)}>Submit</button>
            )}
            {dc.status === 'Draft' && can(PAGE, 'delete') && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Delete draft ${dc.number}?`)
                && act('Deleted.', () => api.deleteDeliveryChallan(dc.id), () => navigate(DC_ROUTE))}>Delete draft</button>
            )}
            {dc.status === 'Submitted' && can(PAGE, 'delete') && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Cancel ${dc.number}? The goods go back into stock.`)
                && act('Cancelled. The goods are back in stock.', () => api.cancelDeliveryChallan(dc.id), fill)}>Cancel challan</button>
            )}
          </div>
        )}
      </div>
      {(error || lookupError) && <p role="alert" className="error">{error ?? lookupError}</p>}
      {notice && <p role="status" className="ok">{notice}</p>}

      <form className="card" onSubmit={save} aria-label="Delivery challan">
        <fieldset disabled={!editable || busy} className="form-grid">
          <label>Customer P.O.
            {editable && isNew ? (
              <select aria-label="Customer P.O." required value={form.customerPoId}
                onChange={(e) => setForm({ ...form, customerPoId: e.target.value })}>
                <option value="">Choose a confirmed P.O.…</option>
                {openPos.map((p) => <option key={p.id} value={p.id}>{`${p.number} · ${p.detail ?? ''}`}</option>)}
              </select>
            ) : (
              <span>{dc ? (can('customer-pos', 'read')
                ? <Link to={`${PO_ROUTE}/${dc.customerPoId}`}>{dc.poNumber}</Link> : dc.poNumber) : '—'}</span>
            )}
            {(dc || po) && <span className="hint">{dc ? `${dc.customerName} · ref. ${dc.customerPoRef}` : `${po!.customerName} · ref. ${po!.customerPoNo}`}</span>}
            {!dc && !po && chosen && <span className="hint">{chosen.detail}</span>}
          </label>
          <label>From store
            {editable ? (
              <select aria-label="From store" required value={form.storeId} onChange={(e) => setForm({ ...form, storeId: e.target.value })}>
                <option value="">Choose…</option>
                {stores.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
              </select>
            ) : <span>{dc?.storeName ?? '—'}</span>}
          </label>
          <label>Date<input type="date" required max={today()} value={form.challanDate} onChange={(e) => setForm({ ...form, challanDate: e.target.value })} /></label>
          <label>Vehicle no.<input maxLength={30} value={form.vehicleNo} onChange={(e) => setForm({ ...form, vehicleNo: e.target.value })} /></label>
          <label>Transporter<input maxLength={100} value={form.transporter} onChange={(e) => setForm({ ...form, transporter: e.target.value })} /></label>
          <label className="span-all">Ship to (if not the customer's address)<textarea rows={2} maxLength={800} value={form.shippingAddress}
            onChange={(e) => setForm({ ...form, shippingAddress: e.target.value })} /></label>
        </fieldset>

        <div className="table-wrap">
          <table aria-label="Goods" className="lines">
            <thead>
              {editable
                ? <tr><th>#</th><th>Item</th><th className="num">Ordered</th><th className="num">Dispatched</th><th className="num">Left</th>
                  <th className="num">In stock</th><th className="num">Dispatch now</th></tr>
                : <tr><th>#</th><th>Item</th><th>HSN</th><th className="num">Quantity</th><th className="num">Cost rate</th>
                  <th className="num">Invoiced</th><th className="num">To invoice</th></tr>}
            </thead>
            <tbody>
              {editable ? po?.lines.map((l, i) => {
                const mine = dc?.lines.find((x) => x.customerPoLineId === l.id);
                const left = l.toDispatch;
                return (
                  <tr key={l.id}>
                    <td>{l.lineNo}</td><td>{l.sku} · {l.productName}</td>
                    <td className="num">{num.format(l.quantity)} {l.uom ?? ''}</td><td className="num">{num.format(l.dispatchedQty)}</td>
                    <td className="num">{num.format(left)}</td>
                    <td className="num">{num.format(mine && dc?.storeId === form.storeId ? mine.inStore : l.inStock)}</td>
                    <td className="num"><input aria-label={`Dispatch line ${l.lineNo}`} type="number" min={0} max={left} step={1}
                      value={rows[i]?.qty ?? ''} onChange={(e) => setRow(i, e.target.value)} /></td>
                  </tr>
                );
              }) : dc?.lines.map((l) => (
                <tr key={l.id}>
                  <td>{l.lineNo}</td><td>{l.sku} · {l.productName}</td><td>{l.hsnCode ?? '—'}</td>
                  <td className="num">{num.format(l.quantity)} {l.uom ?? ''}</td>
                  <td className="num">{dc.status === 'Draft' ? '—' : rate.format(l.costRate)}</td>
                  <td className="num">{num.format(l.invoicedQty)}</td><td className="num">{dc.status === 'Submitted' ? num.format(l.toInvoice) : '—'}</td>
                </tr>
              ))}
            </tbody>
            <tfoot>
              {editable
                ? <tr><td colSpan={6}>Total</td><td className="num">{num.format(totalQty)}</td></tr>
                : <tr><td colSpan={3}>Total</td><td className="num">{num.format(dc?.totalQty ?? 0)}</td>
                  <td className="num">{dc?.status === 'Draft' ? '—' : inr.format(dc?.totalValue ?? 0)}</td><td /><td className="num">{num.format(dc?.toInvoice ?? 0)}</td></tr>}
            </tfoot>
          </table>
          {editable && isNew && openPos.length === 0 && (
            <p className="hint">No confirmed customer P.O. is open. Authorize one in Planning › Authorisation first.</p>
          )}
        </div>

        <fieldset disabled={!editable || busy} className="form-grid">
          <label className="span-all">Remarks<input maxLength={500} value={form.remarks} onChange={(e) => setForm({ ...form, remarks: e.target.value })} /></label>
        </fieldset>
        {editable && (
          <div className="actions">
            <button disabled={busy || !form.customerPoId || !form.storeId}>{busy ? 'Saving…' : 'Save draft'}</button>
            <span className="hint">The goods leave the store when the challan is submitted; the invoice made from it moves no stock.</span>
          </div>
        )}
      </form>

      {dc && dc.invoices.length > 0 && (
        <div className="card">
          <h2>Invoices</h2>
          <ul className="doc-links">
            {dc.invoices.map((i) => (
              <li key={i.id}><Link to={`${INVOICE_ROUTE}/${i.id}`}>{i.number}</Link> · {fmtDate(i.date)} · {inr.format(i.amount)} <DocPill status={i.status} /></li>
            ))}
          </ul>
        </div>
      )}
    </>
  );
}
