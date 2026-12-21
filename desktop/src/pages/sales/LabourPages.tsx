import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import {
  api, type LabourChallan, type LabourChallanSummary, type LabourInvoice, type LabourInvoiceSummary, type LabourWorkOrder,
  type LabourWorkOrderSummary, type PagedResult, type UpsertLabourWorkOrder,
} from '../../api/client';
import { usePermissions } from '../../auth/PermissionsContext';
import { errorText, fmtDate, inr, num, today } from '../inventory/format';
import { DocumentMoney } from '../accounts/DocumentMoney';
import { lineMaths } from './InvoicePages';
import { DocPill, LABOUR_DC_ROUTE, LABOUR_INVOICE_ROUTE, LABOUR_ORDER_ROUTE, Pager, useDocAction, useSalesLookups } from './shared';

const ORDER_PAGE = 'labour-work-orders';
const DC_PAGE = 'labour-challans';
const INV_PAGE = 'labour-work-invoices';
const r2 = (v: number) => Math.round((v + Number.EPSILON) * 100) / 100;
const n = (s: string) => Number(s) || 0;
/** A received order shows "Received"; an issued invoice "Issued". */
const orderLabel = (s: string) => (s === 'Submitted' ? 'Received' : undefined);
const invoiceLabel = (s: string) => (s === 'Submitted' ? 'Issued' : undefined);

/** A paged list with a status filter and search: the three labour lists share it. */
function useList<T>(load: (f: { status: string; search: string; page: number }) => Promise<PagedResult<T>>) {
  const [f, setF] = useState({ status: '', search: '', page: 1 });
  const [search, setSearch] = useState('');
  const [data, setData] = useState<PagedResult<T> | null>(null);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => { const t = setTimeout(() => setF((x) => (x.search === search ? x : { ...x, search, page: 1 })), 300); return () => clearTimeout(t); }, [search]);
  useEffect(() => {
    let alive = true;
    load(f).then((d) => alive && setData(d)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [f, load]);
  return { f, setF, search, setSearch, data, error };
}

function ListToolbar({ status, onStatus, search, setSearch, statuses, placeholder }: {
  status: string; onStatus: (s: string) => void; search: string; setSearch: (s: string) => void;
  statuses: [string, string][]; placeholder: string;
}) {
  return (
    <div className="card toolbar">
      <label>Status
        <select aria-label="Status" value={status} onChange={(e) => onStatus(e.target.value)}>
          <option value="">All</option>{statuses.map(([v, label]) => <option key={v} value={v}>{label}</option>)}
        </select>
      </label>
      <label className="grow">Search<input type="search" placeholder={placeholder} value={search} onChange={(e) => setSearch(e.target.value)} /></label>
    </div>
  );
}

// ---------------------------------------------------------------- Labour Work Orders (GRN cum DC)

/** Sales › Labour Work › Labour Work Orders: customer material received for job work (the description's GRN cum DC). */
export function LabourWorkOrdersPage() {
  const { can } = usePermissions();
  const load = useCallback((f: { status: string; search: string; page: number }) => api.labourWorkOrders(f), []);
  const { f, setF, search, setSearch, data, error } = useList<LabourWorkOrderSummary>(load);
  return (
    <>
      <div className="page-head">
        <h1>Labour work orders</h1>
        {can(ORDER_PAGE, 'write') && <Link className="button" to={`${LABOUR_ORDER_ROUTE}/new`}>Receive material</Link>}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      <ListToolbar status={f.status} onStatus={(status) => setF({ ...f, status, page: 1 })} search={search} setSearch={setSearch} placeholder="Number, customer or their challan"
        statuses={[['Draft', 'Draft'], ['Submitted', 'Received'], ['Completed', 'Completed'], ['Cancelled', 'Cancelled']]} />
      <div className="card table-wrap">
        <table aria-label="Labour work orders">
          <thead>
            <tr><th>Number</th><th>Received</th><th>Customer</th><th>Their challan</th><th className="num">Received qty</th>
              <th className="num">Returned</th><th>Status</th></tr>
          </thead>
          <tbody>
            {data?.items.map((o) => (
              <tr key={o.id}>
                <td><Link to={`${LABOUR_ORDER_ROUTE}/${o.id}`}>{o.number}</Link></td><td>{fmtDate(o.receivedDate)}</td><td>{o.customerName}</td>
                <td>{o.customerDcNo}</td><td className="num">{num.format(o.received)}</td><td className="num">{num.format(o.returned)}</td>
                <td><DocPill status={o.status} label={orderLabel(o.status)} /></td>
              </tr>
            ))}
          </tbody>
        </table>
        {data && data.items.length === 0 && <p className="hint">No labour work orders found.</p>}
        {data && <Pager page={f.page} total={data.total} pageSize={data.pageSize} onPage={(page) => setF({ ...f, page })} />}
      </div>
    </>
  );
}

interface OrderLineForm { productId: string; process: string; quantity: string; rate: string; taxRate: string; sacCode: string }
const blankOrderLine = (): OrderLineForm => ({ productId: '', process: '', quantity: '1', rate: '', taxRate: '18', sacCode: '' });

/** /sales/labour-work-orders/new and /:id. */
export function LabourWorkOrderPage() {
  const { id } = useParams();
  const isNew = !id || id === 'new';
  const navigate = useNavigate();
  const { can } = usePermissions();
  const [order, setOrder] = useState<LabourWorkOrder | null>(null);
  const [form, setForm] = useState({ customerId: '', receivedDate: today(), customerDcNo: '', customerDcDate: '', customerPoRef: '', storeId: '', remarks: '' });
  const [lines, setLines] = useState<OrderLineForm[]>([blankOrderLine()]);
  const { busy, error, setError, notice, act } = useDocAction();
  const editable = isNew ? can(ORDER_PAGE, 'write') : order?.status === 'Draft' && can(ORDER_PAGE, 'update');
  const lookups = useSalesLookups({ customers: editable, items: editable, stores: editable });

  useEffect(() => {
    const main = lookups.stores.find((s) => s.isDefault)?.id ?? lookups.stores[0]?.id;
    if (isNew && main) setForm((f) => ({ ...f, storeId: f.storeId || main }));
  }, [isNew, lookups.stores]);

  const fill = useCallback((o: LabourWorkOrder) => {
    setOrder(o);
    setForm({ customerId: o.customerId, receivedDate: o.receivedDate, customerDcNo: o.customerDcNo, customerDcDate: o.customerDcDate ?? '',
      customerPoRef: o.customerPoRef ?? '', storeId: o.storeId, remarks: o.remarks ?? '' });
    setLines(o.lines.map((l) => ({ productId: l.productId, process: l.process, quantity: String(l.quantity), rate: String(l.rate),
      taxRate: String(l.taxRate), sacCode: l.sacCode ?? '' })));
  }, []);
  useEffect(() => { if (!isNew) api.labourWorkOrder(id!).then(fill).catch((e) => setError(errorText(e))); }, [id, isNew, fill, setError]);

  const payload = (): UpsertLabourWorkOrder => ({
    customerId: form.customerId, receivedDate: form.receivedDate || null, customerDcNo: form.customerDcNo.trim(),
    customerDcDate: form.customerDcDate || null, customerPoRef: form.customerPoRef.trim() || null, storeId: form.storeId || null,
    remarks: form.remarks.trim() || null,
    lines: lines.filter((l) => l.productId).map((l) => ({ productId: l.productId, process: l.process.trim(), quantity: n(l.quantity),
      rate: n(l.rate), taxRate: n(l.taxRate), sacCode: l.sacCode.trim() || null })),
  });
  async function save(e: FormEvent) {
    e.preventDefault();
    await act('Draft saved. Receive it when the material is in.',
      () => (isNew ? api.createLabourWorkOrder(payload()) : api.updateLabourWorkOrder(order!.id, payload())), (saved) => {
        fill(saved);
        if (isNew) navigate(`${LABOUR_ORDER_ROUTE}/${saved.id}`, { replace: true });
      });
  }
  const setLine = (i: number, patch: Partial<OrderLineForm>) => setLines(lines.map((l, j) => (j === i ? { ...l, ...patch } : l)));

  return (
    <>
      <p className="crumbs"><Link to={LABOUR_ORDER_ROUTE}>Labour work orders</Link> › {isNew ? 'New' : order?.number ?? '…'}</p>
      <div className="page-head">
        <h1>{isNew ? 'Receive customer material' : order?.number ?? 'Labour work order'}{' '}
          {order && <DocPill status={order.status} label={orderLabel(order.status)} />}</h1>
        {order && (
          <div className="row-actions">
            {order.status === 'Submitted' && can(DC_PAGE, 'write') && order.lines.some((l) => l.pending > 0) && (
              <Link className="button" to={`${LABOUR_DC_ROUTE}/new?orderId=${order.id}`}>Return material</Link>
            )}
            {order.status === 'Draft' && can(ORDER_PAGE, 'update') && (
              <button disabled={busy} onClick={() => act('Received. Return the worked material on a labour delivery challan.',
                () => api.submitLabourWorkOrder(order.id), fill)}>Receive</button>
            )}
            {order.status === 'Draft' && can(ORDER_PAGE, 'delete') && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Delete draft ${order.number}?`)
                && act('Deleted.', () => api.deleteLabourWorkOrder(order.id), () => navigate(LABOUR_ORDER_ROUTE))}>Delete draft</button>
            )}
            {order.status === 'Submitted' && can(ORDER_PAGE, 'delete') && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Cancel ${order.number}?`)
                && act('Cancelled.', () => api.cancelLabourWorkOrder(order.id), fill)}>Cancel order</button>
            )}
          </div>
        )}
      </div>
      {(error || lookups.lookupError) && <p role="alert" className="error">{error ?? lookups.lookupError}</p>}
      {notice && <p role="status" className="ok">{notice}</p>}

      <form className="card" onSubmit={save} aria-label="Labour work order">
        <fieldset disabled={!editable || busy} className="form-grid">
          <label>Customer
            {editable ? (
              <select aria-label="Customer" required value={form.customerId} onChange={(e) => setForm({ ...form, customerId: e.target.value })}>
                <option value="">Choose…</option>{lookups.customers.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
              </select>
            ) : <span>{order?.customerName}</span>}
          </label>
          <label>Received on<input type="date" required max={today()} value={form.receivedDate}
            onChange={(e) => setForm({ ...form, receivedDate: e.target.value })} /></label>
          <label>Their challan no.<input required maxLength={50} value={form.customerDcNo}
            onChange={(e) => setForm({ ...form, customerDcNo: e.target.value })} /></label>
          <label>Their challan date<input type="date" value={form.customerDcDate}
            onChange={(e) => setForm({ ...form, customerDcDate: e.target.value })} /></label>
          <label>Their order ref.<input maxLength={50} value={form.customerPoRef} onChange={(e) => setForm({ ...form, customerPoRef: e.target.value })} /></label>
          <label>Kept in store
            {editable ? (
              <select aria-label="Kept in store" required value={form.storeId} onChange={(e) => setForm({ ...form, storeId: e.target.value })}>
                {lookups.stores.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
              </select>
            ) : <span>{order?.store}</span>}
          </label>
        </fieldset>

        <div className="table-wrap">
          <table aria-label="Material" className="lines">
            <thead>
              <tr><th>#</th><th>Item</th><th>Work to do</th><th className="num">Quantity</th><th className="num">Labour / unit</th>
                <th className="num">GST %</th><th>SAC</th>{!editable && <><th className="num">Returned</th><th className="num">With us</th></>}</tr>
            </thead>
            <tbody>
              {editable ? lines.map((l, i) => (
                <tr key={i}>
                  <td>{i + 1}</td>
                  <td><select aria-label={`Item ${i + 1}`} required value={l.productId} onChange={(e) => setLine(i, { productId: e.target.value })}>
                    <option value="">Choose an item…</option>
                    {lookups.items.map((it) => <option key={it.id} value={it.id}>{it.sku} · {it.name}</option>)}
                  </select></td>
                  <td><input aria-label={`Process ${i + 1}`} required minLength={2} maxLength={200} value={l.process}
                    onChange={(e) => setLine(i, { process: e.target.value })} /></td>
                  <td className="num"><input aria-label={`Quantity ${i + 1}`} type="number" min={1} step={1} required value={l.quantity}
                    onChange={(e) => setLine(i, { quantity: e.target.value })} /></td>
                  <td className="num"><input aria-label={`Labour rate ${i + 1}`} type="number" min={0} step="0.01" required value={l.rate}
                    onChange={(e) => setLine(i, { rate: e.target.value })} /></td>
                  <td className="num"><input aria-label={`GST ${i + 1}`} type="number" min={0} max={100} step="0.01" required value={l.taxRate}
                    onChange={(e) => setLine(i, { taxRate: e.target.value })} /></td>
                  <td><input aria-label={`SAC ${i + 1}`} maxLength={20} value={l.sacCode} onChange={(e) => setLine(i, { sacCode: e.target.value })} /></td>
                  <td>{lines.length > 1 && <button type="button" className="link danger" onClick={() => setLines(lines.filter((_, j) => j !== i))}>Remove</button>}</td>
                </tr>
              )) : order?.lines.map((l) => (
                <tr key={l.id}>
                  <td>{l.lineNo}</td><td>{l.sku} · {l.productName}</td><td>{l.process}</td>
                  <td className="num">{num.format(l.quantity)} {l.uom ?? ''}</td><td className="num">{inr.format(l.rate)}</td>
                  <td className="num">{l.taxRate}</td><td>{l.sacCode ?? '—'}</td>
                  <td className="num">{num.format(l.returnedQty)}</td><td className="num">{num.format(l.pending)}</td>
                </tr>
              ))}
            </tbody>
          </table>
          {editable && <button type="button" className="link" onClick={() => setLines([...lines, blankOrderLine()])}>+ Add item</button>}
        </div>
        <fieldset disabled={!editable || busy} className="form-grid">
          <label className="span-all">Remarks<input maxLength={500} value={form.remarks} onChange={(e) => setForm({ ...form, remarks: e.target.value })} /></label>
        </fieldset>
        {editable && (
          <div className="actions">
            <button disabled={busy}>{busy ? 'Saving…' : 'Save draft'}</button>
            <span className="hint">The material stays the customer's: it is tracked here, not added to our stock.</span>
          </div>
        )}
      </form>
      {order && (order.challans.length > 0 || order.invoices.length > 0) && (
        <section className="card" aria-label="Documents">
          <h2>Labour delivery challans</h2>
          {order.challans.length === 0 ? <p className="hint">None yet.</p> : (
            <ul className="doc-links">{order.challans.map((c) => (
              <li key={c.id}>{can(DC_PAGE, 'read') ? <Link to={`${LABOUR_DC_ROUTE}/${c.id}`}>{c.number}</Link> : c.number} {c.detail} · {fmtDate(c.date)}{' '}
                <DocPill status={c.status} /></li>
            ))}</ul>
          )}
          <h2>Labour invoices</h2>
          {order.invoices.length === 0 ? <p className="hint">None yet.</p> : (
            <ul className="doc-links">{order.invoices.map((x) => (
              <li key={x.id}>{can(INV_PAGE, 'read') ? <Link to={`${LABOUR_INVOICE_ROUTE}/${x.id}`}>{x.number}</Link> : x.number} {inr.format(x.amount)}
                {' '}· {fmtDate(x.date)} <DocPill status={x.status} label={invoiceLabel(x.status)} /></li>
            ))}</ul>
          )}
        </section>
      )}
    </>
  );
}

// ---------------------------------------------------------------- Labour Delivery Challans

/** Sales › Labour Work › Labour Delivery Challans: worked material going back to the customer. */
export function LabourChallansPage() {
  const { can } = usePermissions();
  const load = useCallback((f: { status: string; search: string; page: number }) => api.labourChallans(f), []);
  const { f, setF, search, setSearch, data, error } = useList<LabourChallanSummary>(load);
  return (
    <>
      <div className="page-head">
        <h1>Labour delivery challans</h1>
        {can(DC_PAGE, 'write') && <Link className="button" to={`${LABOUR_DC_ROUTE}/new`}>New challan</Link>}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      <ListToolbar status={f.status} onStatus={(status) => setF({ ...f, status, page: 1 })} search={search} setSearch={setSearch} placeholder="Number, customer or work order"
        statuses={[['Draft', 'Draft'], ['Submitted', 'Submitted'], ['Cancelled', 'Cancelled']]} />
      <div className="card table-wrap">
        <table aria-label="Labour delivery challans">
          <thead>
            <tr><th>Number</th><th>Date</th><th>Customer</th><th>Work order</th><th className="num">Quantity</th><th className="num">To invoice</th><th>Status</th></tr>
          </thead>
          <tbody>
            {data?.items.map((c) => (
              <tr key={c.id}>
                <td><Link to={`${LABOUR_DC_ROUTE}/${c.id}`}>{c.number}</Link></td><td>{fmtDate(c.challanDate)}</td><td>{c.customerName}</td>
                <td>{c.labourWorkOrderNumber}</td><td className="num">{num.format(c.quantity)}</td>
                <td className="num">{c.status === 'Submitted' ? num.format(c.toInvoice) : '—'}</td><td><DocPill status={c.status} /></td>
              </tr>
            ))}
          </tbody>
        </table>
        {data && data.items.length === 0 && <p className="hint">No labour delivery challans found.</p>}
        {data && <Pager page={f.page} total={data.total} pageSize={data.pageSize} onPage={(page) => setF({ ...f, page })} />}
      </div>
    </>
  );
}

interface DcRow { orderLineId: string; sku: string; name: string; uom: string | null; process: string; pending: number; quantity: string }

/** /sales/labour-challans/new[?orderId=] and /:id. */
export function LabourChallanPage() {
  const { id } = useParams();
  const [params] = useSearchParams();
  const isNew = !id || id === 'new';
  const navigate = useNavigate();
  const { can } = usePermissions();
  const [challan, setChallan] = useState<LabourChallan | null>(null);
  const [orderId, setOrderId] = useState(params.get('orderId') ?? '');
  const [order, setOrder] = useState<LabourWorkOrder | null>(null);
  const [openOrders, setOpenOrders] = useState<LabourWorkOrderSummary[]>([]);
  const [rows, setRows] = useState<DcRow[]>([]);
  const [form, setForm] = useState({ challanDate: today(), vehicleNo: '', remarks: '' });
  const { busy, error, setError, notice, act } = useDocAction();
  const editable = isNew ? can(DC_PAGE, 'write') : challan?.status === 'Draft' && can(DC_PAGE, 'update');

  const fill = useCallback((c: LabourChallan) => {
    setChallan(c);
    setOrderId(c.labourWorkOrderId);
    setForm({ challanDate: c.challanDate, vehicleNo: c.vehicleNo ?? '', remarks: c.remarks ?? '' });
  }, []);
  useEffect(() => { if (!isNew) api.labourChallan(id!).then(fill).catch((e) => setError(errorText(e))); }, [id, isNew, fill, setError]);
  useEffect(() => {
    if (!isNew || !editable) return;
    api.labourWorkOrders({ status: 'Submitted' }).then((p) => setOpenOrders(p.items)).catch((e) => setError(errorText(e)));
  }, [isNew, editable, setError]);
  // The order's lines still with us; a draft keeps its own quantities, a new challan returns everything pending.
  useEffect(() => {
    if (!editable || !orderId) { setOrder(null); setRows([]); return; }
    let alive = true;
    api.labourWorkOrder(orderId).then((o) => {
      if (!alive) return;
      setOrder(o);
      const own = new Map(challan?.lines.map((l) => [l.labourWorkOrderLineId, l.quantity]) ?? []);
      setRows(o.lines.filter((l) => l.pending > 0 || own.has(l.id)).map((l) => ({
        orderLineId: l.id, sku: l.sku, name: l.productName, uom: l.uom, process: l.process, pending: l.pending,
        quantity: String(own.get(l.id) ?? (challan ? '' : l.pending)),
      })));
    }).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [editable, orderId, challan, setError]);

  const chosen = rows.filter((r) => n(r.quantity) > 0);
  async function save(e: FormEvent) {
    e.preventDefault();
    if (chosen.length === 0) { setError('Enter a quantity for at least one line.'); return; }
    const body = { labourWorkOrderId: orderId, challanDate: form.challanDate || null, vehicleNo: form.vehicleNo.trim() || null,
      remarks: form.remarks.trim() || null, lines: chosen.map((r) => ({ labourWorkOrderLineId: r.orderLineId, quantity: n(r.quantity) })) };
    await act('Draft saved. Submit it when the material leaves.',
      () => (isNew ? api.createLabourChallan(body) : api.updateLabourChallan(challan!.id, body)), (saved) => {
        fill(saved);
        if (isNew) navigate(`${LABOUR_DC_ROUTE}/${saved.id}`, { replace: true });
      });
  }
  const toInvoice = challan?.lines.some((l) => l.quantity > l.invoicedQty) ?? false;

  return (
    <>
      <p className="crumbs"><Link to={LABOUR_DC_ROUTE}>Labour delivery challans</Link> › {isNew ? 'New' : challan?.number ?? '…'}</p>
      <div className="page-head">
        <h1>{isNew ? 'New labour delivery challan' : challan?.number ?? 'Labour delivery challan'} {challan && <DocPill status={challan.status} />}</h1>
        {challan && (
          <div className="row-actions">
            {challan.status === 'Submitted' && toInvoice && can(INV_PAGE, 'write') && (
              <Link className="button" to={`${LABOUR_INVOICE_ROUTE}/new?challanId=${challan.id}`}>Labour invoice</Link>
            )}
            {challan.status === 'Draft' && can(DC_PAGE, 'update') && (
              <button disabled={busy} onClick={() => act('Submitted. The material is back with the customer.', () => api.submitLabourChallan(challan.id), fill)}>Submit</button>
            )}
            {challan.status === 'Draft' && can(DC_PAGE, 'delete') && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Delete draft ${challan.number}?`)
                && act('Deleted.', () => api.deleteLabourChallan(challan.id), () => navigate(LABOUR_DC_ROUTE))}>Delete draft</button>
            )}
            {challan.status === 'Submitted' && can(DC_PAGE, 'delete') && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Cancel ${challan.number}?`)
                && act('Cancelled. The material counts as with us again.', () => api.cancelLabourChallan(challan.id), fill)}>Cancel challan</button>
            )}
          </div>
        )}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      {notice && <p role="status" className="ok">{notice}</p>}

      <form className="card" onSubmit={save} aria-label="Labour delivery challan">
        <fieldset disabled={!editable || busy} className="form-grid">
          <label>Labour work order
            {isNew && editable ? (
              <select aria-label="Labour work order" required value={orderId} onChange={(e) => setOrderId(e.target.value)}>
                <option value="">Choose…</option>
                {openOrders.map((o) => <option key={o.id} value={o.id}>{o.number} · {o.customerName} · {o.customerDcNo}</option>)}
                {orderId && !openOrders.some((o) => o.id === orderId) && order && <option value={orderId}>{order.number} · {order.customerName}</option>}
              </select>
            ) : <span>{challan && (can(ORDER_PAGE, 'read')
              ? <Link to={`${LABOUR_ORDER_ROUTE}/${challan.labourWorkOrderId}`}>{challan.labourWorkOrderNumber}</Link> : challan.labourWorkOrderNumber)}</span>}
            {(order ?? challan) && <span className="hint">{order?.customerName ?? challan?.customerName} · their challan {order?.customerDcNo ?? challan?.customerDcNo}</span>}
          </label>
          <label>Date<input type="date" required max={today()} value={form.challanDate} onChange={(e) => setForm({ ...form, challanDate: e.target.value })} /></label>
          <label>Vehicle no.<input maxLength={30} value={form.vehicleNo} onChange={(e) => setForm({ ...form, vehicleNo: e.target.value })} /></label>
        </fieldset>
        <div className="table-wrap">
          <table aria-label="Lines" className="lines">
            <thead>
              <tr><th>Item</th><th>Work done</th><th className="num">{editable ? 'With us' : 'Invoiced'}</th><th className="num">Quantity</th></tr>
            </thead>
            <tbody>
              {editable ? rows.map((r, i) => (
                <tr key={r.orderLineId}>
                  <td>{r.sku} · {r.name}</td><td>{r.process}</td><td className="num">{num.format(r.pending)} {r.uom ?? ''}</td>
                  <td className="num"><input aria-label={`Quantity ${r.sku}`} type="number" min={0} max={r.pending} step={1} value={r.quantity}
                    onChange={(e) => setRows(rows.map((x, j) => (j === i ? { ...x, quantity: e.target.value } : x)))} /></td>
                </tr>
              )) : challan?.lines.map((l) => (
                <tr key={l.id}>
                  <td>{l.sku} · {l.productName}</td><td>{l.process}</td><td className="num">{num.format(l.invoicedQty)}</td>
                  <td className="num">{num.format(l.quantity)} {l.uom ?? ''}</td>
                </tr>
              ))}
            </tbody>
          </table>
          {editable && orderId && order && rows.length === 0 && <p className="hint">Nothing of this order is still with us.</p>}
        </div>
        <fieldset disabled={!editable || busy} className="form-grid">
          <label className="span-all">Remarks<input maxLength={500} value={form.remarks} onChange={(e) => setForm({ ...form, remarks: e.target.value })} /></label>
        </fieldset>
        {editable && (
          <div className="actions">
            <button disabled={busy || !orderId}>{busy ? 'Saving…' : 'Save draft'}</button>
            <span className="hint">The order completes when everything received has gone back.</span>
          </div>
        )}
      </form>
      {challan && challan.invoices.length > 0 && (
        <section className="card" aria-label="Labour invoices">
          <h2>Labour invoices</h2>
          <ul className="doc-links">{challan.invoices.map((x) => (
            <li key={x.id}>{can(INV_PAGE, 'read') ? <Link to={`${LABOUR_INVOICE_ROUTE}/${x.id}`}>{x.number}</Link> : x.number} {inr.format(x.amount)}
              {' '}· {fmtDate(x.date)} <DocPill status={x.status} label={invoiceLabel(x.status)} /></li>
          ))}</ul>
        </section>
      )}
    </>
  );
}

// ---------------------------------------------------------------- Labour Invoices

/** Sales › Labour Work › Labour Work Invoices: the labour charge for material returned. */
export function LabourInvoicesPage() {
  const { can } = usePermissions();
  const load = useCallback((f: { status: string; search: string; page: number }) => api.labourInvoices(f), []);
  const { f, setF, search, setSearch, data, error } = useList<LabourInvoiceSummary>(load);
  return (
    <>
      <div className="page-head">
        <h1>Labour invoices</h1>
        {can(INV_PAGE, 'write') && <Link className="button" to={`${LABOUR_INVOICE_ROUTE}/new`}>New labour invoice</Link>}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      <ListToolbar status={f.status} onStatus={(status) => setF({ ...f, status, page: 1 })} search={search} setSearch={setSearch} placeholder="Number, customer or challan"
        statuses={[['Draft', 'Draft'], ['Submitted', 'Issued'], ['Cancelled', 'Cancelled']]} />
      <div className="card table-wrap">
        <table aria-label="Labour invoices">
          <thead><tr><th>Number</th><th>Date</th><th>Customer</th><th>Challan</th><th className="num">Amount</th><th>Status</th><th /></tr></thead>
          <tbody>
            {data?.items.map((i) => (
              <tr key={i.id}>
                <td><Link to={`${LABOUR_INVOICE_ROUTE}/${i.id}`}>{i.number}</Link></td><td>{fmtDate(i.invoiceDate)}</td><td>{i.customerName}</td>
                <td>{i.labourChallanNumber}</td><td className="num">{inr.format(i.grandTotal)}</td>
                <td><DocPill status={i.status} label={invoiceLabel(i.status)} /></td>
                <td><Link to={`${LABOUR_INVOICE_ROUTE}/${i.id}/print`}>Print</Link></td>
              </tr>
            ))}
          </tbody>
        </table>
        {data && data.items.length === 0 && <p className="hint">No labour invoices found.</p>}
        {data && <Pager page={f.page} total={data.total} pageSize={data.pageSize} onPage={(page) => setF({ ...f, page })} />}
      </div>
    </>
  );
}

interface InvRow {
  challanLineId: string; sku: string; name: string; uom: string | null; process: string; left: number; quantity: string; rate: string; taxRate: string;
}

/** /sales/labour-work-invoices/new[?challanId=] and /:id. */
export function LabourInvoicePage() {
  const { id } = useParams();
  const [params] = useSearchParams();
  const isNew = !id || id === 'new';
  const navigate = useNavigate();
  const { can } = usePermissions();
  const [inv, setInv] = useState<LabourInvoice | null>(null);
  const [challanId, setChallanId] = useState(params.get('challanId') ?? '');
  const [challan, setChallan] = useState<LabourChallan | null>(null);
  const [open, setOpen] = useState<LabourChallanSummary[]>([]);
  const [rows, setRows] = useState<InvRow[]>([]);
  const [form, setForm] = useState({ invoiceDate: today(), dueDate: '', remarks: '' });
  const { busy, error, setError, notice, act } = useDocAction();
  const editable = isNew ? can(INV_PAGE, 'write') : inv?.status === 'Draft' && can(INV_PAGE, 'update');

  const fill = useCallback((i: LabourInvoice) => {
    setInv(i);
    setChallanId(i.labourChallanId);
    setForm({ invoiceDate: i.invoiceDate, dueDate: i.dueDate, remarks: i.remarks ?? '' });
  }, []);
  useEffect(() => { if (!isNew) api.labourInvoice(id!).then(fill).catch((e) => setError(errorText(e))); }, [id, isNew, fill, setError]);
  useEffect(() => {
    if (!isNew || !editable) return;
    api.labourChallans({ toInvoice: true }).then((p) => setOpen(p.items)).catch((e) => setError(errorText(e)));
  }, [isNew, editable, setError]);
  // The challan's lines left to bill at the order's labour rate and GST; a draft keeps its own figures.
  useEffect(() => {
    if (!editable || !challanId) { setChallan(null); setRows([]); return; }
    let alive = true;
    api.labourChallan(challanId).then((c) => {
      if (!alive) return;
      setChallan(c);
      const own = new Map(inv?.lines.map((l) => [l.labourChallanLineId, l]) ?? []);
      setRows(c.lines.filter((l) => l.quantity > l.invoicedQty || own.has(l.id)).map((l) => {
        const o = own.get(l.id);
        return {
          challanLineId: l.id, sku: l.sku, name: l.productName, uom: l.uom, process: l.process, left: l.quantity - l.invoicedQty,
          quantity: String(o?.quantity ?? (inv ? '' : l.quantity - l.invoicedQty)), rate: String(o?.rate ?? l.rate), taxRate: String(o?.taxRate ?? l.taxRate),
        };
      }));
    }).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [editable, challanId, inv, setError]);

  const chosen = rows.filter((r) => n(r.quantity) > 0);
  const maths = chosen.map((r) => lineMaths(n(r.quantity), n(r.rate), 0, n(r.taxRate)));
  const sub = r2(maths.reduce((s, m) => s + m.amount, 0));
  const tax = r2(maths.reduce((s, m) => s + m.tax, 0));
  const grand = Math.round(sub + tax);
  const shown = inv && !editable ? { sub: inv.subTotal, tax: inv.taxTotal, roundOff: inv.roundOff, grand: inv.grandTotal } : { sub, tax, roundOff: r2(grand - sub - tax), grand };

  async function save(e: FormEvent) {
    e.preventDefault();
    if (chosen.length === 0) { setError('Enter a quantity for at least one line.'); return; }
    const body = { labourChallanId: challanId, invoiceDate: form.invoiceDate || null, dueDate: form.dueDate || null, remarks: form.remarks.trim() || null,
      lines: chosen.map((r) => ({ labourChallanLineId: r.challanLineId, quantity: n(r.quantity), rate: n(r.rate), taxRate: n(r.taxRate) })) };
    await act('Draft saved. Issue it to bill the customer.',
      () => (isNew ? api.createLabourInvoice(body) : api.updateLabourInvoice(inv!.id, body)), (saved) => {
        fill(saved);
        if (isNew) navigate(`${LABOUR_INVOICE_ROUTE}/${saved.id}`, { replace: true });
      });
  }
  const setRow = (i: number, patch: Partial<InvRow>) => setRows(rows.map((r, j) => (j === i ? { ...r, ...patch } : r)));
  const half = (v: number) => r2(v / 2);

  return (
    <>
      <p className="crumbs"><Link to={LABOUR_INVOICE_ROUTE}>Labour invoices</Link> › {isNew ? 'New' : inv?.number ?? '…'}</p>
      <div className="page-head">
        <h1>{isNew ? 'New labour invoice' : inv?.number ?? 'Labour invoice'} {inv && <DocPill status={inv.status} label={invoiceLabel(inv.status)} />}</h1>
        {inv && (
          <div className="row-actions">
            <Link className="button" to={`${LABOUR_INVOICE_ROUTE}/${inv.id}/print`}>Print</Link>
            {inv.status === 'Draft' && can(INV_PAGE, 'update') && (
              <button disabled={busy} onClick={() => act('Invoice issued.', () => api.submitLabourInvoice(inv.id), fill)}>Issue invoice</button>
            )}
            {inv.status === 'Draft' && can(INV_PAGE, 'delete') && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Delete draft ${inv.number}?`)
                && act('Deleted.', () => api.deleteLabourInvoice(inv.id), () => navigate(LABOUR_INVOICE_ROUTE))}>Delete draft</button>
            )}
            {inv.status === 'Submitted' && can(INV_PAGE, 'delete') && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Cancel ${inv.number}?`)
                && act('Cancelled. The challan can be billed again.', () => api.cancelLabourInvoice(inv.id), fill)}>Cancel invoice</button>
            )}
          </div>
        )}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      {notice && <p role="status" className="ok">{notice}</p>}
      {inv?.status === 'Submitted' && <DocumentMoney kind="labour-invoice" id={inv.id} partyId={inv.customerId} />}

      <form className="card" onSubmit={save} aria-label="Labour invoice">
        <fieldset disabled={!editable || busy} className="form-grid">
          <label>Labour delivery challan
            {isNew && editable ? (
              <select aria-label="Labour delivery challan" required value={challanId} onChange={(e) => setChallanId(e.target.value)}>
                <option value="">Choose…</option>
                {open.map((c) => <option key={c.id} value={c.id}>{c.number} · {c.customerName} · {c.toInvoice} to bill</option>)}
                {challanId && !open.some((c) => c.id === challanId) && challan && <option value={challanId}>{challan.number} · {challan.customerName}</option>}
              </select>
            ) : <span>{inv && (can(DC_PAGE, 'read') ? <Link to={`${LABOUR_DC_ROUTE}/${inv.labourChallanId}`}>{inv.labourChallanNumber}</Link> : inv.labourChallanNumber)}</span>}
            {(challan ?? inv) && <span className="hint">{challan?.customerName ?? inv?.customerName} · work order {challan?.labourWorkOrderNumber ?? inv?.labourWorkOrderNumber}</span>}
          </label>
          <label>Invoice date<input type="date" required max={today()} value={form.invoiceDate} onChange={(e) => setForm({ ...form, invoiceDate: e.target.value })} /></label>
          <label>Due date<input type="date" min={form.invoiceDate} value={form.dueDate} onChange={(e) => setForm({ ...form, dueDate: e.target.value })} />
            {editable && <span className="hint">Empty = the customer's payment terms.</span>}</label>
        </fieldset>
        <div className="table-wrap">
          <table aria-label="Lines" className="lines">
            <thead>
              <tr><th>Item</th><th>Work done</th>{editable && <th className="num">Left to bill</th>}<th className="num">Quantity</th>
                <th className="num">Labour / unit</th><th className="num">GST %</th><th className="num">Amount</th></tr>
            </thead>
            <tbody>
              {editable ? rows.map((r, i) => (
                <tr key={r.challanLineId}>
                  <td>{r.sku} · {r.name}</td><td>{r.process}</td><td className="num">{num.format(r.left)} {r.uom ?? ''}</td>
                  <td className="num"><input aria-label={`Quantity ${r.sku}`} type="number" min={0} max={r.left} step={1} value={r.quantity}
                    onChange={(e) => setRow(i, { quantity: e.target.value })} /></td>
                  <td className="num"><input aria-label={`Labour rate ${r.sku}`} type="number" min={0} step="0.01" value={r.rate}
                    onChange={(e) => setRow(i, { rate: e.target.value })} /></td>
                  <td className="num"><input aria-label={`GST ${r.sku}`} type="number" min={0} max={100} step="0.01" value={r.taxRate}
                    onChange={(e) => setRow(i, { taxRate: e.target.value })} /></td>
                  <td className="num">{inr.format(n(r.quantity) > 0 ? lineMaths(n(r.quantity), n(r.rate), 0, n(r.taxRate)).amount : 0)}</td>
                </tr>
              )) : inv?.lines.map((l) => (
                <tr key={l.lineNo}>
                  <td>{l.sku} · {l.productName}</td><td>{l.process}</td><td className="num">{num.format(l.quantity)} {l.uom ?? ''}</td>
                  <td className="num">{inr.format(l.rate)}</td><td className="num">{l.taxRate}</td><td className="num">{inr.format(l.amount)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
        <fieldset disabled={!editable || busy} className="form-grid">
          <label className="span-all">Remarks<input maxLength={500} value={form.remarks} onChange={(e) => setForm({ ...form, remarks: e.target.value })} /></label>
        </fieldset>
        <table className="totals" aria-label="Totals">
          <tbody>
            <tr><th>Taxable</th><td className="num">{inr.format(shown.sub)}</td></tr>
            {inv && !editable ? (inv.interState
              ? <tr><th>IGST</th><td className="num">{inr.format(inv.taxTotal)}</td></tr>
              : <>
                <tr><th>CGST</th><td className="num">{inr.format(half(inv.taxTotal))}</td></tr>
                <tr><th>SGST</th><td className="num">{inr.format(r2(inv.taxTotal - half(inv.taxTotal)))}</td></tr>
              </>)
              : <tr><th>GST</th><td className="num">{inr.format(shown.tax)}</td></tr>}
            <tr><th>Round off</th><td className="num">{inr.format(shown.roundOff)}</td></tr>
            <tr className="grand"><th>Grand total</th><td className="num">{inr.format(shown.grand)}</td></tr>
          </tbody>
        </table>
        {inv && !editable && <p className="hint">{inv.amountInWords}</p>}
        {editable && (
          <div className="actions">
            <button disabled={busy || !challanId}>{busy ? 'Saving…' : 'Save draft'}</button>
            <span className="hint">A service: no stock moves.</span>
          </div>
        )}
      </form>
    </>
  );
}

/** /sales/labour-work-invoices/:id/print — A4 tax invoice for the labour charge. */
export function LabourInvoicePrintPage() {
  const { id } = useParams();
  const [inv, setInv] = useState<LabourInvoice | null>(null);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => { api.labourInvoice(id!).then(setInv).catch((e) => setError(errorText(e))); }, [id]);
  useEffect(() => { if (inv) document.title = `${inv.number} · ${inv.billingName}`; }, [inv]);

  if (error) return <p role="alert" className="error">{error}</p>;
  if (!inv) return <p className="hint">Loading…</p>;
  const co = inv.company;
  const half = (v: number) => r2(v / 2);
  return (
    <div className="print-page">
      <div className="print-toolbar no-print">
        <Link to={`${LABOUR_INVOICE_ROUTE}/${inv.id}`}>‹ Back to {inv.number}</Link>
        <span className="hint">Built-in layout</span>
        <button onClick={() => window.print()}>Print</button>
      </div>
      <article className="invoice" aria-label="Labour invoice">
        {inv.status !== 'Submitted' && <div className="watermark" aria-hidden>{inv.status === 'Draft' ? 'DRAFT' : 'CANCELLED'}</div>}
        <header className="invoice-head">
          <div>
            <h1>{co.name}</h1>
            {co.address && <p className="pre">{co.address}</p>}
            <p>{[co.state, co.phone, co.email].filter(Boolean).join(' · ')}</p>
            {co.taxId && <p><strong>GSTIN:</strong> {co.taxId}</p>}
          </div>
          <div className="invoice-title">
            <h2>Tax Invoice (Job Work)</h2>
            <dl>
              <dt>Invoice no.</dt><dd>{inv.number}</dd>
              <dt>Date</dt><dd>{fmtDate(inv.invoiceDate)}</dd>
              <dt>Due date</dt><dd>{fmtDate(inv.dueDate)}</dd>
              <dt>Our challan</dt><dd>{inv.labourChallanNumber}</dd>
              <dt>Your challan</dt><dd>{inv.customerDcNo}</dd>
            </dl>
          </div>
        </header>
        <section className="invoice-parties">
          <div>
            <h3>Bill to</h3>
            <p><strong>{inv.billingName}</strong></p>
            {inv.billingAddress && <p className="pre">{inv.billingAddress}</p>}
            {inv.billingTaxId && <p>GSTIN: {inv.billingTaxId}</p>}
          </div>
          <div>
            <h3>Job work</h3>
            <p>Work order {inv.labourWorkOrderNumber}</p>
            {inv.billingState && <p>Place of supply: {inv.billingState}</p>}
          </div>
        </section>
        <table className="invoice-lines" aria-label="Labour invoice lines">
          <thead>
            <tr><th>#</th><th>Item / work done</th><th>SAC</th><th className="num">Qty</th><th className="num">Rate</th>
              <th className="num">Taxable</th><th className="num">GST %</th><th className="num">GST</th><th className="num">Amount</th></tr>
          </thead>
          <tbody>
            {inv.lines.map((l) => (
              <tr key={l.lineNo}>
                <td>{l.lineNo}</td><td>{l.productName}<div className="hint">{l.sku} · {l.process}</div></td><td>{l.sacCode ?? '—'}</td>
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
                {inv.interState ? <th className="num">IGST</th> : <><th className="num">CGST</th><th className="num">SGST</th></>}</tr>
            </thead>
            <tbody>
              {inv.taxSummary.map((t) => (
                <tr key={t.taxRate}>
                  <td className="num">{t.taxRate}</td><td className="num">{inr.format(t.taxable)}</td>
                  {inv.interState ? <td className="num">{inr.format(t.tax)}</td>
                    : <><td className="num">{inr.format(half(t.tax))}</td><td className="num">{inr.format(r2(t.tax - half(t.tax)))}</td></>}
                </tr>
              ))}
            </tbody>
          </table>
          <dl className="invoice-totals">
            <dt>Sub-total</dt><dd>{inr.format(inv.subTotal)}</dd>
            <dt>{inv.interState ? 'IGST' : 'CGST + SGST'}</dt><dd>{inr.format(inv.taxTotal)}</dd>
            {inv.roundOff !== 0 && <><dt>Round off</dt><dd>{inr.format(inv.roundOff)}</dd></>}
            <dt className="grand">Total</dt><dd className="grand">{inr.format(inv.grandTotal)}</dd>
          </dl>
        </section>
        <p className="words"><strong>Amount in words:</strong> {inv.amountInWords}</p>
        {inv.remarks && <p><strong>Remarks:</strong> {inv.remarks}</p>}
        <footer className="invoice-sign">
          <p className="hint">Labour charges only: the material is the customer's and was returned on our challan.</p>
          <div><p>For {co.name}</p><p className="sign-line">Authorised signatory</p></div>
        </footer>
      </article>
    </div>
  );
}
