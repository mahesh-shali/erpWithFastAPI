import { useCallback, useEffect, useMemo, useState, type FormEvent } from 'react';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import {
  api, PO_TYPES, type ItemLookup, type PagedResult, type PurchaseOrder, type PurchaseOrderSummary, type PurchaseOrderType,
  type UpsertPurchaseOrder, type Vendor,
} from '../../api/client';
import { TermList, termListId } from '../../components/MasterSuggestions';
import { usePermissions } from '../../auth/PermissionsContext';
import { errorText, fmtDate, inr, num, today } from '../inventory/format';
import { DocPill, Pager, useDocAction } from '../sales/shared';
import { GRN_ROUTE, PURCHASE_ORDER_ROUTE, SUBCONTRACT_CHALLAN_ROUTE, SUBCONTRACT_ORDER_ROUTE } from './routes';

const PAGE = 'purchase-orders';
const APPROVAL_TYPE = 'purchase-order';

/** Purchase & Subcontract › Orders › Purchase Orders: orders placed on vendors, authorised in Planning › Authorisation. */
export function PurchaseOrdersPage() {
  const { can } = usePermissions();
  const [f, setF] = useState({ status: '', approval: '', search: '', page: 1 });
  const [search, setSearch] = useState('');
  const [data, setData] = useState<PagedResult<PurchaseOrderSummary> | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => { const t = setTimeout(() => setF((x) => (x.search === search ? x : { ...x, search, page: 1 })), 300); return () => clearTimeout(t); }, [search]);
  useEffect(() => {
    let alive = true;
    api.purchaseOrders(f).then((d) => alive && setData(d)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [f]);

  return (
    <>
      <div className="page-head">
        <h1>Purchase orders</h1>
        {can(PAGE, 'write') && <Link className="button" to={`${PURCHASE_ORDER_ROUTE}/new`}>New purchase order</Link>}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      <div className="card toolbar">
        <label>Status
          <select aria-label="Status" value={f.status} onChange={(e) => setF({ ...f, status: e.target.value, page: 1 })}>
            <option value="">All</option><option>Pending</option><option>Completed</option><option>Short Closed</option><option>Cancelled</option>
          </select>
        </label>
        <label>Approval
          <select aria-label="Approval" value={f.approval} onChange={(e) => setF({ ...f, approval: e.target.value, page: 1 })}>
            <option value="">All</option><option>Pending</option><option>Authorized</option><option>Rejected</option>
          </select>
        </label>
        <label className="grow">Search<input type="search" placeholder="Number, vendor or quotation ref." value={search}
          onChange={(e) => setSearch(e.target.value)} /></label>
      </div>
      <div className="card table-wrap">
        <table aria-label="Purchase orders">
          <thead>
            <tr><th>Number</th><th>Date</th><th>Type</th><th>Vendor</th><th>Delivery</th><th className="num">Ordered</th>
              <th className="num">Received</th><th className="num">Total</th><th>Approval</th><th>Status</th></tr>
          </thead>
          <tbody>
            {data?.items.map((p) => (
              <tr key={p.id}>
                <td><Link to={`${PURCHASE_ORDER_ROUTE}/${p.id}`}>{p.number}</Link></td>
                <td>{fmtDate(p.poDate)}</td><td>{p.poType}</td><td>{p.vendorName}</td>
                <td>{p.deliveryDate ? fmtDate(p.deliveryDate) : '—'}</td>
                <td className="num">{num.format(p.orderedQty)}</td><td className="num">{num.format(p.receivedQty)}</td>
                <td className="num">{inr.format(p.grandTotal)}</td>
                <td><DocPill status={p.approvalStatus} /></td><td><DocPill status={p.status} /></td>
              </tr>
            ))}
          </tbody>
        </table>
        {data && data.items.length === 0 && <p className="hint">No purchase orders found.</p>}
        {data && <Pager page={f.page} total={data.total} pageSize={data.pageSize} onPage={(page) => setF({ ...f, page })} />}
      </div>
    </>
  );
}

interface LineForm { productId: string; quantity: string; rate: string; discountPercent: string; taxRate: string; dueDate: string }
const emptyLine = (): LineForm => ({ productId: '', quantity: '1', rate: '', discountPercent: '0', taxRate: '', dueDate: '' });
const r2 = (v: number) => Math.round((v + Number.EPSILON) * 100) / 100;

/** Same maths as PurchaseOrderService.Totals on the server (the saved order shows the server's figures). Purchase bills use it too. */
export function poTotals(lines: Pick<LineForm, 'quantity' | 'rate' | 'discountPercent' | 'taxRate'>[], charges: { freight: number; pf: number; insurance: number; other: number }) {
  const rows = lines.map((l) => {
    const gross = r2((Number(l.quantity) || 0) * r2(Number(l.rate) || 0));
    const amount = r2(gross * (100 - (Number(l.discountPercent) || 0)) / 100);
    const rate = Number(l.taxRate) || 0;
    return { gross, amount, tax: r2(amount * rate / 100), rate };
  });
  const gross = rows.reduce((s, r) => s + r.gross, 0);
  const sub = rows.reduce((s, r) => s + r.amount, 0);
  const chargeSum = charges.freight + charges.pf + charges.insurance;
  const chargesTax = r2(chargeSum * Math.max(0, ...rows.map((r) => r.rate)) / 100);
  const tax = rows.reduce((s, r) => s + r.tax, 0) + chargesTax;
  const exact = sub + chargeSum + tax + charges.other;
  const grand = Math.sign(exact) * Math.round(Math.abs(exact));
  return { rows, gross, discount: gross - sub, sub, taxable: sub + chargeSum, chargesTax, tax, grand, roundOff: r2(grand - exact) };
}

/** /purchase/orders/new and /:id: create or edit until authorised; authorise / reject here too with the right. */
export function PurchaseOrderPage() {
  const { id } = useParams();
  const [params] = useSearchParams();
  const isNew = !id || id === 'new';
  const navigate = useNavigate();
  const { can } = usePermissions();
  const [vendors, setVendors] = useState<Vendor[]>([]);
  const [items, setItems] = useState<ItemLookup[]>([]);
  const [po, setPo] = useState<PurchaseOrder | null>(null);
  const [form, setForm] = useState({
    vendorId: '', poType: (params.get('type') === 'Subcontract' ? 'Subcontract' : 'Purchase') as PurchaseOrderType, poDate: today(), deliveryDate: '', vendorQuoteRef: '', paymentTerms: '',
    deliveryTerms: '', remarks: '', freight: '0', packingForwarding: '0', insurance: '0', otherCharges: '0',
  });
  const [lines, setLines] = useState<LineForm[]>([emptyLine()]);
  const [rejecting, setRejecting] = useState<string | null>(null);
  const { busy, error, setError, notice, act } = useDocAction();

  useEffect(() => {
    let alive = true;
    // Approvers may open an order without rights on the vendor or item lists: the saved order carries the names.
    if (can(PAGE, 'write') || can(PAGE, 'update')) {
      Promise.all([api.lookupVendors(), api.lookupItems()])
        .then(([v, i]) => { if (alive) { setVendors(v); setItems(i); } })
        .catch((e) => alive && setError(errorText(e)));
    }
    return () => { alive = false; };
  }, [can, setError]);

  const fill = useCallback((p: PurchaseOrder) => {
    setPo(p);
    setForm({
      vendorId: p.vendorId, poType: p.poType, poDate: p.poDate, deliveryDate: p.deliveryDate ?? '', vendorQuoteRef: p.vendorQuoteRef ?? '',
      paymentTerms: p.paymentTerms ?? '', deliveryTerms: p.deliveryTerms ?? '', remarks: p.remarks ?? '', freight: String(p.freight),
      packingForwarding: String(p.packingForwarding), insurance: String(p.insurance), otherCharges: String(p.otherCharges),
    });
    setLines(p.lines.map((l) => ({
      productId: l.productId, quantity: String(l.quantity), rate: String(l.rate), discountPercent: String(l.discountPercent),
      taxRate: String(l.taxRate), dueDate: l.dueDate ?? '',
    })));
  }, []);
  useEffect(() => { if (!isNew) api.purchaseOrder(id!).then(fill).catch((e) => setError(errorText(e))); }, [id, isNew, fill, setError]);

  const open = po?.status === 'Pending';
  const editable = isNew ? can(PAGE, 'write') : !!po && open && po.approvalStatus !== 'Authorized' && can(PAGE, 'update');
  const canDecide = !!po && open && po.approvalStatus === 'Pending' && can('authorisation', 'update');
  const itemById = useMemo(() => new Map(items.map((i) => [i.id, i])), [items]);
  const vendor = vendors.find((v) => v.id === form.vendorId);
  const n = (s: string) => Number(s) || 0;
  const t = poTotals(lines, { freight: n(form.freight), pf: n(form.packingForwarding), insurance: n(form.insurance), other: n(form.otherCharges) });
  const shown = po && !editable
    ? { gross: po.grossTotal, discount: po.discountTotal, sub: po.subTotal, taxable: po.taxableTotal, tax: po.taxTotal, roundOff: po.roundOff, grand: po.grandTotal }
    : t;

  const payload = (): UpsertPurchaseOrder => ({
    vendorId: form.vendorId, poType: form.poType, poDate: form.poDate || null, deliveryDate: form.deliveryDate || null,
    vendorQuoteRef: form.vendorQuoteRef.trim() || null, paymentTerms: form.paymentTerms.trim() || null,
    deliveryTerms: form.deliveryTerms.trim() || null, remarks: form.remarks.trim() || null,
    freight: n(form.freight), packingForwarding: n(form.packingForwarding), insurance: n(form.insurance), otherCharges: n(form.otherCharges),
    lines: lines.filter((l) => l.productId).map((l) => ({
      productId: l.productId, quantity: Number(l.quantity), rate: Number(l.rate), discountPercent: n(l.discountPercent),
      taxRate: l.taxRate === '' ? null : Number(l.taxRate), dueDate: l.dueDate || null,
    })),
  });

  async function save(e: FormEvent) {
    e.preventDefault();
    const resubmit = po?.approvalStatus === 'Rejected';
    await act(resubmit ? 'Saved and sent for approval again.' : 'Saved. It now waits for authorisation.',
      () => (isNew ? api.createPurchaseOrder(payload()) : api.updatePurchaseOrder(po!.id, payload())), (saved) => {
        fill(saved);
        if (isNew) navigate(`${PURCHASE_ORDER_ROUTE}/${saved.id}`, { replace: true });
      });
  }

  const reload = () => api.purchaseOrder(po!.id);
  const setLine = (i: number, patch: Partial<LineForm>) => setLines(lines.map((l, j) => (j === i ? { ...l, ...patch } : l)));
  const pickItem = (i: number, productId: string) => {
    const it = itemById.get(productId);
    setLine(i, { productId, rate: lines[i].rate || String(it?.standardCost || it?.unitPrice || ''), taxRate: lines[i].taxRate || String(it?.taxRate ?? 0) });
  };
  const pickVendor = (vendorId: string) => {
    const v = vendors.find((x) => x.id === vendorId);
    setForm({ ...form, vendorId, paymentTerms: form.paymentTerms || (v?.paymentTermsDays ? `${v.paymentTermsDays} days` : '') });
  };
  const half = (v: number) => r2(v / 2);

  return (
    <>
      <p className="crumbs"><Link to={PURCHASE_ORDER_ROUTE}>Purchase orders</Link> › {isNew ? 'New' : po?.number ?? '…'}</p>
      <div className="page-head">
        <h1>
          {isNew ? 'New purchase order' : po?.number ?? 'Purchase order'}{' '}
          {po && <><DocPill status={po.approvalStatus} /> <DocPill status={po.status} /></>}
        </h1>
        {po && (
          <div className="row-actions">
            {canDecide && (
              <>
                <button disabled={busy} onClick={() => act('Authorized. Material can now be received against it.',
                  () => api.approve(APPROVAL_TYPE, po.id).then(reload), fill)}>Authorize</button>
                <button className="link danger" disabled={busy} onClick={() => setRejecting('')}>Reject</button>
              </>
            )}
            {editable && can(PAGE, 'delete') && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Delete ${po.number}?`)
                && act('Deleted.', () => api.deletePurchaseOrder(po.id), () => navigate(PURCHASE_ORDER_ROUTE))}>Delete</button>
            )}
            {open && po.approvalStatus === 'Authorized' && can('goods-receipts', 'write') && po.lines.some((l) => l.pending > 0) && (
              <Link className="button" to={`${GRN_ROUTE}/new?poId=${po.id}`}>Receive goods</Link>
            )}
            {open && po.poType === 'Subcontract' && po.approvalStatus === 'Authorized' && can('subcontract-challans', 'write') && (
              <Link className="button" to={`${SUBCONTRACT_CHALLAN_ROUTE}/new?poId=${po.id}`}>Send material</Link>
            )}
            {po.poType === 'Subcontract' && can('subcontract-orders', 'read') && (
              <Link className="link" to={`${SUBCONTRACT_ORDER_ROUTE}/${po.id}`}>Material at vendor</Link>
            )}
            {open && po.approvalStatus === 'Authorized' && can(PAGE, 'update') && po.lines.some((l) => l.receivedQty > 0) && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Short-close ${po.number}? What is still pending won't be received.`)
                && act('Short-closed. Nothing more will be received against it.', () => api.shortClosePurchaseOrder(po.id), fill)}>Short close</button>
            )}
            {open && po.approvalStatus === 'Authorized' && can(PAGE, 'delete') && po.lines.every((l) => l.receivedQty === 0) && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Cancel ${po.number}?`)
                && act('Cancelled.', () => api.cancelPurchaseOrder(po.id), fill)}>Cancel order</button>
            )}
          </div>
        )}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      {notice && <p role="status" className="ok">{notice}</p>}
      {po?.approvalStatus === 'Rejected' && (
        <p className="error" role="note">Rejected by {po.approvedBy ?? 'an approver'}: {po.approvalRemarks}. Change the order and save it to send it again.</p>
      )}
      {po?.approvalStatus === 'Authorized' && (
        <p className="hint">Authorized by {po.approvedBy ?? '—'}{po.approvedAt ? ` on ${fmtDate(po.approvedAt)}` : ''}.</p>
      )}
      {rejecting !== null && po && (
        <form className="card form-grid" aria-label="Reject order" onSubmit={(e) => {
          e.preventDefault();
          void act('Rejected. The order goes back to its author.', () => api.reject(APPROVAL_TYPE, po.id, rejecting.trim()).then(reload),
            (p) => { fill(p); setRejecting(null); });
        }}>
          <label className="span-all">Reason for rejecting<input required minLength={3} maxLength={500} value={rejecting}
            onChange={(e) => setRejecting(e.target.value)} /></label>
          <div className="actions">
            <button className="danger" disabled={busy}>Reject order</button>
            <button type="button" className="link" onClick={() => setRejecting(null)}>Keep pending</button>
          </div>
        </form>
      )}

      <form className="card" onSubmit={save} aria-label="Purchase order">
        <fieldset disabled={!editable || busy} className="form-grid">
          <label>Vendor
            <select aria-label="Vendor" required value={form.vendorId} onChange={(e) => pickVendor(e.target.value)}>
              <option value="">Choose…</option>
              {vendors.map((v) => <option key={v.id} value={v.id}>{v.name}{v.city ? ` · ${v.city}` : ''}</option>)}
              {po && !vendors.some((v) => v.id === po.vendorId) && <option value={po.vendorId}>{po.vendorName}</option>}
            </select>
            {(vendor || po) && <span className="hint">GSTIN {vendor?.taxId ?? po?.vendorTaxId ?? '—'} · {vendor?.state ?? po?.vendorState ?? 'state not set'}</span>}
          </label>
          <label>Order type
            <select aria-label="Order type" value={form.poType} onChange={(e) => setForm({ ...form, poType: e.target.value as PurchaseOrderType })}>
              {PO_TYPES.map((x) => <option key={x}>{x}</option>)}
            </select>
          </label>
          <label>P.O. date<input type="date" required max={today()} value={form.poDate} onChange={(e) => setForm({ ...form, poDate: e.target.value })} /></label>
          <label>Delivery date<input type="date" min={form.poDate} value={form.deliveryDate}
            onChange={(e) => setForm({ ...form, deliveryDate: e.target.value })} /></label>
          <label>Vendor quotation ref.<input maxLength={50} value={form.vendorQuoteRef} onChange={(e) => setForm({ ...form, vendorQuoteRef: e.target.value })} /></label>
          <label>Payment terms<input maxLength={200} list={termListId('Payment')} value={form.paymentTerms}
            onChange={(e) => setForm({ ...form, paymentTerms: e.target.value })} /><TermList kind="Payment" /></label>
          <label>Delivery terms<input maxLength={200} list={termListId('Delivery')} value={form.deliveryTerms}
            onChange={(e) => setForm({ ...form, deliveryTerms: e.target.value })} /><TermList kind="Delivery" /></label>
        </fieldset>

        <div className="table-wrap">
          <table aria-label="Items" className="lines">
            <thead>
              <tr><th>#</th><th>Item</th><th className="num">Quantity</th><th className="num">Rate</th><th className="num">Disc. %</th>
                <th className="num">GST %</th><th>Due date</th><th className="num">Amount</th>
                {po && po.approvalStatus === 'Authorized' && <><th className="num">Received</th><th className="num">Pending</th></>}
                {editable && <th />}</tr>
            </thead>
            <tbody>
              {lines.map((l, i) => {
                const saved = po && !editable ? po.lines[i] : undefined;
                const item = itemById.get(l.productId);
                return (
                  <tr key={i}>
                    <td>{i + 1}</td>
                    <td>
                      {editable ? (
                        <select aria-label={`Item ${i + 1}`} required value={l.productId} onChange={(e) => pickItem(i, e.target.value)}>
                          <option value="">Choose an item…</option>
                          {items.map((it) => <option key={it.id} value={it.id}>{it.sku} · {it.name}</option>)}
                        </select>
                      ) : <>{saved?.sku ?? item?.sku} · {saved?.productName ?? item?.name}</>}
                      {item && editable && <div className="hint">In stock: {num.format(item.stockQuantity)} {item.uom ?? ''}</div>}
                    </td>
                    <td className="num">{editable ? <input aria-label={`Quantity ${i + 1}`} type="number" min={1} step={1} required value={l.quantity}
                      onChange={(e) => setLine(i, { quantity: e.target.value })} /> : num.format(Number(l.quantity))}</td>
                    <td className="num">{editable ? <input aria-label={`Rate ${i + 1}`} type="number" min={0} step="0.01" required value={l.rate}
                      onChange={(e) => setLine(i, { rate: e.target.value })} /> : inr.format(Number(l.rate))}</td>
                    <td className="num">{editable ? <input aria-label={`Discount ${i + 1}`} type="number" min={0} max={100} step="0.01" value={l.discountPercent}
                      onChange={(e) => setLine(i, { discountPercent: e.target.value })} /> : l.discountPercent}</td>
                    <td className="num">{editable ? <input aria-label={`GST ${i + 1}`} type="number" min={0} max={100} step="0.01" value={l.taxRate}
                      onChange={(e) => setLine(i, { taxRate: e.target.value })} /> : l.taxRate}</td>
                    <td>{editable ? <input aria-label={`Due date ${i + 1}`} type="date" min={form.poDate} value={l.dueDate}
                      onChange={(e) => setLine(i, { dueDate: e.target.value })} /> : (l.dueDate ? fmtDate(l.dueDate) : '—')}</td>
                    <td className="num">{inr.format(saved ? saved.amount : t.rows[i].amount)}</td>
                    {saved && po!.approvalStatus === 'Authorized' && <>
                      <td className="num">{num.format(saved.receivedQty)}</td><td className="num">{num.format(saved.pending)}</td>
                    </>}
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
          <h3>Charges</h3>
          <label>Freight<input type="number" min={0} step="0.01" value={form.freight} onChange={(e) => setForm({ ...form, freight: e.target.value })} /></label>
          <label>Packing &amp; forwarding<input type="number" min={0} step="0.01" value={form.packingForwarding}
            onChange={(e) => setForm({ ...form, packingForwarding: e.target.value })} /></label>
          <label>Insurance<input type="number" min={0} step="0.01" value={form.insurance} onChange={(e) => setForm({ ...form, insurance: e.target.value })} /></label>
          <label>Other charges (no GST)<input type="number" min={0} step="0.01" value={form.otherCharges}
            onChange={(e) => setForm({ ...form, otherCharges: e.target.value })} /></label>
          <p className="hint span-all">Freight, packing &amp; forwarding and insurance carry GST at the highest rate among the items.</p>
          <label className="span-all">Remarks<input maxLength={500} value={form.remarks} onChange={(e) => setForm({ ...form, remarks: e.target.value })} /></label>
        </fieldset>

        <table className="totals" aria-label="Totals">
          <tbody>
            <tr><th>Gross</th><td className="num">{inr.format(shown.gross)}</td></tr>
            <tr><th>Discount</th><td className="num">{inr.format(shown.discount)}</td></tr>
            <tr><th>Sub-total</th><td className="num">{inr.format(shown.sub)}</td></tr>
            <tr><th>Taxable total</th><td className="num">{inr.format(shown.taxable)}</td></tr>
            {po && !editable ? (po.isInterState
              ? <tr><th>IGST</th><td className="num">{inr.format(po.taxTotal)}</td></tr>
              : <>
                <tr><th>CGST</th><td className="num">{inr.format(half(po.taxTotal))}</td></tr>
                <tr><th>SGST</th><td className="num">{inr.format(r2(po.taxTotal - half(po.taxTotal)))}</td></tr>
              </>)
              : <tr><th>GST</th><td className="num">{inr.format(shown.tax)}</td></tr>}
            <tr><th>Other charges</th><td className="num">{inr.format(n(form.otherCharges))}</td></tr>
            <tr><th>Round off</th><td className="num">{inr.format(shown.roundOff)}</td></tr>
            <tr className="grand"><th>Grand total</th><td className="num">{inr.format(shown.grand)}</td></tr>
          </tbody>
        </table>
        {po && !editable && <p className="hint">{po.amountInWords}</p>}

        {editable && (
          <div className="actions">
            <button disabled={busy}>{busy ? 'Saving…' : 'Save'}</button>
            <span className="hint">Saved orders wait in Planning › Authorisation until authorized.</span>
          </div>
        )}
      </form>

      {po && po.approvalStatus === 'Authorized' && (
        <section className="card" aria-label="Goods received">
          <h2>Goods received</h2>
          {po.receipts.length === 0 ? <p className="hint">Nothing received yet.</p> : (
            <ul className="doc-links">{po.receipts.map((g) => (
              <li key={g.id}><Link to={`${GRN_ROUTE}/${g.id}`}>{g.number}</Link> {num.format(g.amount)} units
                {g.detail ? ` · vendor DC ${g.detail}` : ''} · {fmtDate(g.date)} <DocPill status={g.status} /></li>
            ))}</ul>
          )}
        </section>
      )}
    </>
  );
}
