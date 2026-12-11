import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import {
  api, type PagedResult, type SubcontractChallan, type SubcontractChallanSummary, type SubcontractOrder, type SubcontractOrderSummary,
  type UpsertSubcontractChallan,
} from '../../api/client';
import { usePermissions } from '../../auth/PermissionsContext';
import { errorText, fmtDate, inr, num, rate, today } from '../inventory/format';
import { DocPill, Pager, useDocAction, useSalesLookups } from '../sales/shared';
import { GRN_ROUTE, PURCHASE_ORDER_ROUTE, SUBCONTRACT_CHALLAN_ROUTE, SUBCONTRACT_ORDER_ROUTE } from './routes';

const ORDERS = 'subcontract-orders';
const CHALLANS = 'subcontract-challans';

/** Purchase & Subcontract › Subcontract › Subcontract Orders: Subcontract P.O.s with the material sent out against them. */
export function SubcontractOrdersPage() {
  const { can } = usePermissions();
  const [f, setF] = useState({ open: false, search: '', page: 1 });
  const [search, setSearch] = useState('');
  const [data, setData] = useState<PagedResult<SubcontractOrderSummary> | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => { const t = setTimeout(() => setF((x) => (x.search === search ? x : { ...x, search, page: 1 })), 300); return () => clearTimeout(t); }, [search]);
  useEffect(() => {
    let alive = true;
    api.subcontractOrders(f).then((d) => alive && setData(d)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [f]);

  return (
    <>
      <div className="page-head">
        <h1>Subcontract orders</h1>
        {can('purchase-orders', 'write') && <Link className="button" to={`${PURCHASE_ORDER_ROUTE}/new?type=Subcontract`}>New subcontract order</Link>}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      <div className="card toolbar">
        <label className="check"><input type="checkbox" checked={f.open} onChange={(e) => setF({ ...f, open: e.target.checked, page: 1 })} />
          Only open orders</label>
        <label className="grow">Search<input type="search" placeholder="Order number or vendor" value={search}
          onChange={(e) => setSearch(e.target.value)} /></label>
      </div>
      <div className="card table-wrap">
        <table aria-label="Subcontract orders">
          <thead>
            <tr><th>Order</th><th>Date</th><th>Vendor</th><th className="num">Ordered</th><th className="num">Received</th>
              <th className="num">Material sent</th><th className="num">Challans</th><th>Approval</th><th>Status</th></tr>
          </thead>
          <tbody>
            {data?.items.map((o) => (
              <tr key={o.id}>
                <td><Link to={`${SUBCONTRACT_ORDER_ROUTE}/${o.id}`}>{o.number}</Link></td>
                <td>{fmtDate(o.poDate)}</td><td>{o.vendorName}</td>
                <td className="num">{num.format(o.orderedQty)}</td><td className="num">{num.format(o.receivedQty)}</td>
                <td className="num">{inr.format(o.materialValue)}</td><td className="num">{num.format(o.challanCount)}</td>
                <td><DocPill status={o.approvalStatus} /></td><td><DocPill status={o.status} /></td>
              </tr>
            ))}
          </tbody>
        </table>
        {data && data.items.length === 0 && <p className="hint">No subcontract orders found. Raise a purchase order of type Subcontract.</p>}
        {data && <Pager page={f.page} total={data.total} pageSize={data.pageSize} onPage={(page) => setF({ ...f, page })} />}
      </div>
    </>
  );
}

/** /purchase/subcontract-orders/:id: what each processed item needs, the material sent for it and what came back. */
export function SubcontractOrderPage() {
  const { id } = useParams();
  const { can } = usePermissions();
  const [o, setO] = useState<SubcontractOrder | null>(null);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => { api.subcontractOrder(id!).then(setO).catch((e) => setError(errorText(e))); }, [id]);

  return (
    <>
      <p className="crumbs"><Link to={SUBCONTRACT_ORDER_ROUTE}>Subcontract orders</Link> › {o?.number ?? '…'}</p>
      <div className="page-head">
        <h1>{o?.number ?? 'Subcontract order'} {o && <DocPill status={o.status} />}</h1>
        {o && (
          <div className="row-actions">
            {o.canSendMaterial && can(CHALLANS, 'write') && (
              <Link className="button" to={`${SUBCONTRACT_CHALLAN_ROUTE}/new?poId=${o.id}`}>Send material</Link>
            )}
            {o.canSendMaterial && can('goods-receipts', 'write') && o.lines.some((l) => l.pending > 0) && (
              <Link className="button" to={`${GRN_ROUTE}/new?poId=${o.id}`}>Receive goods</Link>
            )}
            {can('purchase-orders', 'read') && <Link className="link" to={`${PURCHASE_ORDER_ROUTE}/${o.id}`}>Open the purchase order</Link>}
          </div>
        )}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      {o && (
        <>
          <div className="card form-grid">
            <div><span className="hint">Vendor</span><div>{o.vendorName}</div></div>
            <div><span className="hint">Order date</span><div>{fmtDate(o.poDate)}</div></div>
            <div><span className="hint">Approval</span><div><DocPill status={o.approvalStatus} /></div></div>
            <div><span className="hint">Order value</span><div>{inr.format(o.grandTotal)}</div></div>
            <div><span className="hint">Material sent</span><div>{inr.format(o.materialValue)}</div></div>
          </div>
          <div className="card table-wrap">
            <table aria-label="Processed items" className="lines">
              <thead>
                <tr><th>#</th><th>Processed item</th><th className="num">Ordered</th><th className="num">Received</th><th className="num">Pending</th>
                  <th>Material sent</th><th className="num">Processing / unit</th><th className="num">Material / unit</th></tr>
              </thead>
              <tbody>
                {o.lines.map((l) => (
                  <tr key={l.purchaseOrderLineId}>
                    <td>{l.lineNo}</td><td>{l.sku} · {l.productName}</td>
                    <td className="num">{num.format(l.quantity)} {l.uom ?? ''}</td><td className="num">{num.format(l.receivedQty)}</td>
                    <td className="num">{num.format(l.pending)}</td>
                    <td>{l.materials.length === 0 ? <span className="hint">Nothing yet</span> : l.materials.map((m) => (
                      <div key={m.productId}>{m.sku} · {num.format(m.sentQty)} {m.uom ?? ''} ({inr.format(m.value)})</div>
                    ))}</td>
                    <td className="num">{rate.format(l.rate)}</td><td className="num">{rate.format(l.materialRate)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
            <p className="hint">Goods received back go into stores at processing + material per unit.</p>
          </div>
          <section className="card">
            <h2>Challans</h2>
            {o.challans.length === 0 ? <p className="hint">No material sent yet.</p> : (
              <table aria-label="Challans">
                <thead><tr><th>Challan</th><th>Date</th><th>Store</th><th className="num">Value</th><th>Status</th></tr></thead>
                <tbody>
                  {o.challans.map((c) => (
                    <tr key={c.id}>
                      <td>{can(CHALLANS, 'read') ? <Link to={`${SUBCONTRACT_CHALLAN_ROUTE}/${c.id}`}>{c.number}</Link> : c.number}</td>
                      <td>{fmtDate(c.date)}</td><td>{c.detail}</td>
                      <td className="num">{c.status === 'Draft' ? <span className="hint">{num.format(c.amount)} units, draft</span> : inr.format(c.amount)}</td>
                      <td><DocPill status={c.status} /></td>
                    </tr>
                  ))}
                </tbody>
              </table>
            )}
          </section>
          <section className="card">
            <h2>Goods received back</h2>
            {o.receipts.length === 0 ? <p className="hint">Nothing received yet.</p> : (
              <table aria-label="Goods received">
                <thead><tr><th>GRN</th><th>Date</th><th className="num">Quantity</th><th>Inspection</th><th>Status</th></tr></thead>
                <tbody>
                  {o.receipts.map((g) => (
                    <tr key={g.id}>
                      <td>{can('goods-receipts', 'read') ? <Link to={`${GRN_ROUTE}/${g.id}`}>{g.number}</Link> : g.number}</td>
                      <td>{fmtDate(g.date)}</td><td className="num">{num.format(g.amount)}</td><td>{g.detail}</td><td><DocPill status={g.status} /></td>
                    </tr>
                  ))}
                </tbody>
              </table>
            )}
          </section>
        </>
      )}
    </>
  );
}

/** Purchase & Subcontract › Subcontract › Subcontract Challans: material sent out to subcontract vendors. */
export function SubcontractChallansPage() {
  const { can } = usePermissions();
  const [f, setF] = useState({ status: '', search: '', page: 1 });
  const [search, setSearch] = useState('');
  const [data, setData] = useState<PagedResult<SubcontractChallanSummary> | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => { const t = setTimeout(() => setF((x) => (x.search === search ? x : { ...x, search, page: 1 })), 300); return () => clearTimeout(t); }, [search]);
  useEffect(() => {
    let alive = true;
    api.subcontractChallans(f).then((d) => alive && setData(d)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [f]);

  return (
    <>
      <div className="page-head">
        <h1>Subcontract challans</h1>
        {can(CHALLANS, 'write') && <Link className="button" to={`${SUBCONTRACT_CHALLAN_ROUTE}/new`}>New challan</Link>}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      <div className="card toolbar">
        <label>Status
          <select aria-label="Status" value={f.status} onChange={(e) => setF({ ...f, status: e.target.value, page: 1 })}>
            <option value="">All</option><option>Draft</option><option>Submitted</option><option>Cancelled</option>
          </select>
        </label>
        <label className="grow">Search<input type="search" placeholder="Challan or order number, vendor or store" value={search}
          onChange={(e) => setSearch(e.target.value)} /></label>
      </div>
      <div className="card table-wrap">
        <table aria-label="Subcontract challans">
          <thead>
            <tr><th>Number</th><th>Date</th><th>Order</th><th>Vendor</th><th>From store</th>
              <th className="num">Quantity</th><th className="num">Value</th><th>Status</th></tr>
          </thead>
          <tbody>
            {data?.items.map((c) => (
              <tr key={c.id}>
                <td><Link to={`${SUBCONTRACT_CHALLAN_ROUTE}/${c.id}`}>{c.number}</Link></td>
                <td>{fmtDate(c.challanDate)}</td><td>{c.poNumber}</td><td>{c.vendorName}</td><td>{c.storeName}</td>
                <td className="num">{num.format(c.totalQty)}</td>
                <td className="num">{c.status === 'Draft' ? '—' : inr.format(c.totalValue)}</td><td><DocPill status={c.status} /></td>
              </tr>
            ))}
          </tbody>
        </table>
        {data && data.items.length === 0 && <p className="hint">No subcontract challans found.</p>}
        {data && <Pager page={f.page} total={data.total} pageSize={data.pageSize} onPage={(page) => setF({ ...f, page })} />}
      </div>
    </>
  );
}

interface Row { purchaseOrderLineId: string; productId: string; qty: string; remarks: string }
const emptyRow = (poLineId = ''): Row => ({ purchaseOrderLineId: poLineId, productId: '', qty: '', remarks: '' });

/** /purchase/subcontract-challans/new[?poId=] and /:id: material out of a store to the vendor of a Subcontract P.O. */
export function SubcontractChallanPage() {
  const { id } = useParams();
  const [params] = useSearchParams();
  const isNew = !id || id === 'new';
  const navigate = useNavigate();
  const { can } = usePermissions();
  const [challan, setChallan] = useState<SubcontractChallan | null>(null);
  const [orders, setOrders] = useState<SubcontractOrderSummary[]>([]);
  const [order, setOrder] = useState<SubcontractOrder | null>(null);
  const [rows, setRows] = useState<Row[]>([emptyRow()]);
  const [form, setForm] = useState({ purchaseOrderId: params.get('poId') ?? '', storeId: '', challanDate: today(), vehicleNo: '', remarks: '' });
  const { busy, error, setError, notice, act } = useDocAction();

  const editable = isNew ? can(CHALLANS, 'write') : challan?.status === 'Draft' && can(CHALLANS, 'update');
  const { stores, items, lookupError } = useSalesLookups({ stores: !!editable, items: !!editable });

  useEffect(() => {
    if (!editable) return;
    let alive = true;
    api.subcontractOrders({ open: true }).then((r) => alive && setOrders(r.items)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [editable, setError]);
  useEffect(() => {
    if (isNew && !form.storeId && stores.length) setForm((x) => ({ ...x, storeId: (stores.find((s) => s.isDefault) ?? stores[0]).id }));
  }, [isNew, stores, form.storeId]);

  const fill = useCallback((c: SubcontractChallan) => {
    setChallan(c);
    setForm({ purchaseOrderId: c.purchaseOrderId, storeId: c.storeId, challanDate: c.challanDate, vehicleNo: c.vehicleNo ?? '', remarks: c.remarks ?? '' });
    setRows(c.lines.map((l) => ({ purchaseOrderLineId: l.purchaseOrderLineId, productId: l.productId, qty: String(l.quantity), remarks: l.remarks ?? '' })));
  }, []);
  useEffect(() => { if (!isNew) api.subcontractChallan(id!).then(fill).catch((e) => setError(errorText(e))); }, [id, isNew, fill, setError]);

  // The chosen order's processed items: each material row says which one it is for.
  useEffect(() => {
    if (!editable || !form.purchaseOrderId) { setOrder(null); return; }
    let alive = true;
    api.subcontractOrder(form.purchaseOrderId).then((o) => {
      if (!alive) return;
      setOrder(o);
      setRows((rs) => rs.map((r) => (o.lines.some((l) => l.purchaseOrderLineId === r.purchaseOrderLineId) ? r
        : { ...r, purchaseOrderLineId: o.lines[0]?.purchaseOrderLineId ?? '' })));
    }).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [editable, form.purchaseOrderId, setError]);

  const payload = (): UpsertSubcontractChallan => ({
    purchaseOrderId: form.purchaseOrderId, storeId: form.storeId, challanDate: form.challanDate || null,
    vehicleNo: form.vehicleNo.trim() || null, remarks: form.remarks.trim() || null,
    lines: rows.filter((r) => r.productId && Number(r.qty) > 0).map((r) => ({
      purchaseOrderLineId: r.purchaseOrderLineId, productId: r.productId, quantity: Number(r.qty), remarks: r.remarks.trim() || null,
    })),
  });
  const totalQty = rows.reduce((s, r) => s + (Number(r.qty) || 0), 0);

  async function save(e: FormEvent) {
    e.preventDefault();
    if (payload().lines.length === 0) { setError('Choose a material and a quantity for at least one line.'); return; }
    await act('Draft saved. Submit it when the material leaves.',
      () => (isNew ? api.createSubcontractChallan(payload()) : api.updateSubcontractChallan(challan!.id, payload())), (saved) => {
        fill(saved);
        if (isNew) navigate(`${SUBCONTRACT_CHALLAN_ROUTE}/${saved.id}`, { replace: true });
      });
  }
  const setRow = (i: number, patch: Partial<Row>) => setRows(rows.map((r, j) => (j === i ? { ...r, ...patch } : r)));
  const chosen = orders.find((o) => o.id === form.purchaseOrderId);

  return (
    <>
      <p className="crumbs"><Link to={SUBCONTRACT_CHALLAN_ROUTE}>Subcontract challans</Link> › {isNew ? 'New' : challan?.number ?? '…'}</p>
      <div className="page-head">
        <h1>{isNew ? 'New subcontract challan' : challan?.number ?? 'Subcontract challan'} {challan && <DocPill status={challan.status} />}</h1>
        {challan && (
          <div className="row-actions">
            {challan.status === 'Draft' && can(CHALLANS, 'update') && (
              <button disabled={busy} onClick={() => act('Submitted. The material is out of stock and with the vendor.',
                () => api.submitSubcontractChallan(challan.id), fill)}>Submit</button>
            )}
            {challan.status === 'Draft' && can(CHALLANS, 'delete') && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Delete draft ${challan.number}?`)
                && act('Deleted.', () => api.deleteSubcontractChallan(challan.id), () => navigate(SUBCONTRACT_CHALLAN_ROUTE))}>Delete draft</button>
            )}
            {challan.status === 'Submitted' && can(CHALLANS, 'delete') && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Cancel ${challan.number}? The material goes back into stock.`)
                && act('Cancelled. The material is back in stock.', () => api.cancelSubcontractChallan(challan.id), fill)}>Cancel challan</button>
            )}
          </div>
        )}
      </div>
      {(error || lookupError) && <p role="alert" className="error">{error ?? lookupError}</p>}
      {notice && <p role="status" className="ok">{notice}</p>}

      <form className="card" onSubmit={save} aria-label="Subcontract challan">
        <fieldset disabled={!editable || busy} className="form-grid">
          <label>Subcontract order
            {editable && isNew ? (
              <select aria-label="Subcontract order" required value={form.purchaseOrderId}
                onChange={(e) => setForm({ ...form, purchaseOrderId: e.target.value })}>
                <option value="">Choose an authorized order…</option>
                {orders.map((o) => <option key={o.id} value={o.id}>{`${o.number} · ${o.vendorName}`}</option>)}
              </select>
            ) : (
              <span>{challan ? (can(ORDERS, 'read')
                ? <Link to={`${SUBCONTRACT_ORDER_ROUTE}/${challan.purchaseOrderId}`}>{challan.poNumber}</Link> : challan.poNumber) : '—'}</span>
            )}
            {(chosen || challan) && <span className="hint">{chosen?.vendorName ?? challan?.vendorName}</span>}
          </label>
          <label>From store
            {editable ? (
              <select aria-label="From store" required value={form.storeId} onChange={(e) => setForm({ ...form, storeId: e.target.value })}>
                <option value="">Choose…</option>
                {stores.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
              </select>
            ) : <span>{challan?.storeName ?? '—'}</span>}
          </label>
          <label>Date<input type="date" required max={today()} value={form.challanDate} onChange={(e) => setForm({ ...form, challanDate: e.target.value })} /></label>
          <label>Vehicle no.<input maxLength={30} value={form.vehicleNo} onChange={(e) => setForm({ ...form, vehicleNo: e.target.value })} /></label>
        </fieldset>

        <div className="table-wrap">
          <table aria-label="Material" className="lines">
            <thead>
              {editable
                ? <tr><th>#</th><th>For (processed item)</th><th>Material</th><th className="num">Quantity</th><th>Remarks</th><th /></tr>
                : <tr><th>#</th><th>For (processed item)</th><th>Material</th><th className="num">Quantity</th><th className="num">Rate</th>
                  <th className="num">Value</th><th>Remarks</th></tr>}
            </thead>
            <tbody>
              {editable ? rows.map((r, i) => {
                const item = items.find((x) => x.id === r.productId);
                const saved = challan?.lines.find((l) => l.productId === r.productId);
                return (
                  <tr key={i}>
                    <td>{i + 1}</td>
                    <td>
                      <select aria-label={`For line ${i + 1}`} required value={r.purchaseOrderLineId} onChange={(e) => setRow(i, { purchaseOrderLineId: e.target.value })}>
                        <option value="">Choose…</option>
                        {order?.lines.map((l) => <option key={l.purchaseOrderLineId} value={l.purchaseOrderLineId}>{`${l.sku} · ${l.productName}`}</option>)}
                      </select>
                    </td>
                    <td>
                      <select aria-label={`Material line ${i + 1}`} value={r.productId} onChange={(e) => setRow(i, { productId: e.target.value })}>
                        <option value="">Choose…</option>
                        {items.map((x) => <option key={x.id} value={x.id}>{`${x.sku} · ${x.name}`}</option>)}
                      </select>
                      {item && <span className="hint">{saved && challan?.storeId === form.storeId
                        ? `${num.format(saved.inStore)} in ${challan.storeName}` : `${num.format(item.stockQuantity)} on hand`}</span>}
                    </td>
                    <td className="num"><input aria-label={`Quantity line ${i + 1}`} type="number" min={1} step={1} value={r.qty}
                      onChange={(e) => setRow(i, { qty: e.target.value })} /></td>
                    <td><input aria-label={`Remarks line ${i + 1}`} maxLength={200} value={r.remarks} onChange={(e) => setRow(i, { remarks: e.target.value })} /></td>
                    <td>{rows.length > 1 && <button type="button" className="link danger" onClick={() => setRows(rows.filter((_, j) => j !== i))}>Remove</button>}</td>
                  </tr>
                );
              }) : challan?.lines.map((l) => (
                <tr key={l.id}>
                  <td>{l.lineNo}</td><td>{l.forSku} · {l.forName}</td><td>{l.sku} · {l.productName}</td>
                  <td className="num">{num.format(l.quantity)} {l.uom ?? ''}</td>
                  <td className="num">{challan.status === 'Draft' ? '—' : rate.format(l.rate)}</td>
                  <td className="num">{challan.status === 'Draft' ? '—' : inr.format(l.amount)}</td><td>{l.remarks}</td>
                </tr>
              ))}
            </tbody>
            <tfoot>
              <tr><td colSpan={3}>Total</td><td className="num">{num.format(editable ? totalQty : challan?.totalQty ?? 0)}</td>
                {editable ? <td colSpan={2} /> : <><td /><td className="num">{challan?.status === 'Draft' ? '—' : inr.format(challan?.totalValue ?? 0)}</td><td /></>}</tr>
            </tfoot>
          </table>
          {editable && (
            <button type="button" className="link" onClick={() => setRows([...rows, emptyRow(order?.lines[0]?.purchaseOrderLineId)])}>+ Add material</button>
          )}
          {editable && isNew && orders.length === 0 && (
            <p className="hint">No authorized subcontract order is open. Raise a purchase order of type Subcontract and authorize it first.</p>
          )}
        </div>

        <fieldset disabled={!editable || busy} className="form-grid">
          <label className="span-all">Remarks<input maxLength={500} value={form.remarks} onChange={(e) => setForm({ ...form, remarks: e.target.value })} /></label>
        </fieldset>
        {editable && (
          <div className="actions">
            <button disabled={busy || !form.purchaseOrderId || !form.storeId}>{busy ? 'Saving…' : 'Save draft'}</button>
            <span className="hint">The material leaves at the store's valuation rate when the challan is submitted.</span>
          </div>
        )}
      </form>
    </>
  );
}
