import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import {
  api, type BillableLine, type PagedResult, type PurchaseBill, type PurchaseBillSummary, type UpsertPurchaseBill, type Vendor,
} from '../../api/client';
import { usePermissions } from '../../auth/PermissionsContext';
import { errorText, fmtDate, inr, num, today } from '../inventory/format';
import { DocumentMoney } from '../accounts/DocumentMoney';
import { DocPill, Pager, useDocAction } from '../sales/shared';
import { poTotals } from './PurchaseOrderPages';
import { BILL_ROUTE, DEBIT_NOTE_ROUTE, GRN_ROUTE } from './routes';

const PAGE = 'purchase-bills';
const r2 = (v: number) => Math.round((v + Number.EPSILON) * 100) / 100;

/** Purchase & Subcontract › Bills › Purchase Bills: vendors' tax invoices booked against accepted goods. */
export function PurchaseBillsPage() {
  const { can } = usePermissions();
  const [f, setF] = useState({ status: '', search: '', page: 1 });
  const [search, setSearch] = useState('');
  const [data, setData] = useState<PagedResult<PurchaseBillSummary> | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => { const t = setTimeout(() => setF((x) => (x.search === search ? x : { ...x, search, page: 1 })), 300); return () => clearTimeout(t); }, [search]);
  useEffect(() => {
    let alive = true;
    api.purchaseBills(f).then((d) => alive && setData(d)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [f]);

  return (
    <>
      <div className="page-head">
        <h1>Purchase bills</h1>
        {can(PAGE, 'write') && <Link className="button" to={`${BILL_ROUTE}/new`}>New purchase bill</Link>}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      <div className="card toolbar">
        <label>Status
          <select aria-label="Status" value={f.status} onChange={(e) => setF({ ...f, status: e.target.value, page: 1 })}>
            <option value="">All</option><option>Draft</option><option>Submitted</option><option>Cancelled</option>
          </select>
        </label>
        <label className="grow">Search<input type="search" placeholder="Bill number, vendor or their invoice no." value={search}
          onChange={(e) => setSearch(e.target.value)} /></label>
      </div>
      <div className="card table-wrap">
        <table aria-label="Purchase bills">
          <thead>
            <tr><th>Number</th><th>Date</th><th>Vendor</th><th>Vendor invoice</th><th>Due</th>
              <th className="num">Lines</th><th className="num">Amount</th><th>Status</th></tr>
          </thead>
          <tbody>
            {data?.items.map((b) => (
              <tr key={b.id}>
                <td><Link to={`${BILL_ROUTE}/${b.id}`}>{b.number}</Link></td>
                <td>{fmtDate(b.billDate)}</td><td>{b.vendorName}</td><td>{b.vendorInvoiceNo} · {fmtDate(b.vendorInvoiceDate)}</td>
                <td>{b.dueDate ? fmtDate(b.dueDate) : '—'}</td><td className="num">{b.lineCount}</td>
                <td className="num">{inr.format(b.grandTotal)}</td><td><DocPill status={b.status} /></td>
              </tr>
            ))}
          </tbody>
        </table>
        {data && data.items.length === 0 && <p className="hint">No purchase bills found.</p>}
        {data && <Pager page={f.page} total={data.total} pageSize={data.pageSize} onPage={(page) => setF({ ...f, page })} />}
      </div>
    </>
  );
}

/** One accepted GRN line. quantity '' or 0 leaves it off the bill; rate, discount and GST follow the vendor's invoice. */
interface Row {
  goodsReceiptLineId: string; goodsReceiptId: string; grnNumber: string; poNumber: string; sku: string; name: string; uom: string | null;
  pending: number; poRate: number; quantity: string; rate: string; discountPercent: string; taxRate: string;
}

/**
 * Rows for the form: a draft's own lines first (with what was entered), then every other accepted, unbilled line of the
 * vendor. A new bill opened from a GRN fills in only that GRN's quantities; otherwise everything pending is filled in.
 */
function rowsFor(billable: BillableLine[], bill: PurchaseBill | null, grnId: string | null): Row[] {
  const own: Row[] = bill?.lines.map((l) => ({
    goodsReceiptLineId: l.goodsReceiptLineId, goodsReceiptId: l.goodsReceiptId, grnNumber: l.grnNumber, poNumber: l.poNumber, sku: l.sku,
    name: l.productName, uom: l.uom, pending: l.pendingQty, poRate: l.poRate, quantity: String(l.quantity), rate: String(l.rate),
    discountPercent: String(l.discountPercent), taxRate: String(l.taxRate),
  })) ?? [];
  const onBill = new Set(own.map((r) => r.goodsReceiptLineId));
  const rest = billable.filter((l) => !onBill.has(l.goodsReceiptLineId)).map((l): Row => ({
    goodsReceiptLineId: l.goodsReceiptLineId, goodsReceiptId: l.goodsReceiptId, grnNumber: l.grnNumber, poNumber: l.poNumber, sku: l.sku,
    name: l.productName, uom: l.uom, pending: l.pendingQty, poRate: l.rate,
    quantity: !bill && (!grnId || grnId === l.goodsReceiptId) ? String(l.pendingQty) : '',
    rate: String(l.rate), discountPercent: String(l.discountPercent), taxRate: String(l.taxRate),
  }));
  return [...own, ...rest];
}

/** /purchase/bills/new[?vendorId=&grnId=] and /:id: book the vendor's invoice against accepted GRN quantities. */
export function PurchaseBillPage() {
  const { id } = useParams();
  const [params] = useSearchParams();
  const isNew = !id || id === 'new';
  const navigate = useNavigate();
  const { can } = usePermissions();
  const [vendors, setVendors] = useState<Vendor[]>([]);
  const [bill, setBill] = useState<PurchaseBill | null>(null);
  const [rows, setRows] = useState<Row[]>([]);
  const [form, setForm] = useState({
    vendorId: params.get('vendorId') ?? '', billDate: today(), vendorInvoiceNo: '', vendorInvoiceDate: today(), dueDate: '', remarks: '',
    freight: '0', packingForwarding: '0', insurance: '0', otherCharges: '0',
  });
  const { busy, error, setError, notice, act } = useDocAction();
  const grnId = params.get('grnId');

  const editable = isNew ? can(PAGE, 'write') : bill?.status === 'Draft' && can(PAGE, 'update');

  useEffect(() => {
    if (!editable) return;
    let alive = true;
    api.lookupVendors().then((v) => alive && setVendors(v)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [editable, setError]);

  const fill = useCallback((b: PurchaseBill) => {
    setBill(b);
    setForm({ vendorId: b.vendorId, billDate: b.billDate, vendorInvoiceNo: b.vendorInvoiceNo, vendorInvoiceDate: b.vendorInvoiceDate,
      dueDate: b.dueDate ?? '', remarks: b.remarks ?? '', freight: String(b.freight), packingForwarding: String(b.packingForwarding),
      insurance: String(b.insurance), otherCharges: String(b.otherCharges) });
  }, []);
  useEffect(() => { if (!isNew) api.purchaseBill(id!).then(fill).catch((e) => setError(errorText(e))); }, [id, isNew, fill, setError]);

  // The vendor's accepted, unbilled lines (refetched when the vendor or the saved bill changes).
  useEffect(() => {
    if (!editable || !form.vendorId) { setRows([]); return; }
    let alive = true;
    api.billableLines(form.vendorId).then((l) => alive && setRows(rowsFor(l, bill, grnId))).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [editable, form.vendorId, bill, grnId, setError]);

  const n = (s: string) => Number(s) || 0;
  const chosen = rows.filter((r) => n(r.quantity) > 0);
  const t = poTotals(chosen, { freight: n(form.freight), pf: n(form.packingForwarding), insurance: n(form.insurance), other: n(form.otherCharges) });
  const lineAmount = (r: Row) => r2(r2(n(r.quantity) * n(r.rate)) * (100 - n(r.discountPercent)) / 100);
  const vendor = vendors.find((v) => v.id === form.vendorId);

  const payload = (): UpsertPurchaseBill => ({
    vendorId: form.vendorId, billDate: form.billDate || null, vendorInvoiceNo: form.vendorInvoiceNo.trim(),
    vendorInvoiceDate: form.vendorInvoiceDate, dueDate: form.dueDate || null, remarks: form.remarks.trim() || null,
    freight: n(form.freight), packingForwarding: n(form.packingForwarding), insurance: n(form.insurance), otherCharges: n(form.otherCharges),
    lines: chosen.map((r) => ({ goodsReceiptLineId: r.goodsReceiptLineId, quantity: n(r.quantity), rate: n(r.rate),
      discountPercent: n(r.discountPercent), taxRate: n(r.taxRate) })),
  });

  async function save(e: FormEvent) {
    e.preventDefault();
    if (chosen.length === 0) { setError('Enter a quantity for at least one item.'); return; }
    await act('Draft saved. Submit it to book the bill.',
      () => (isNew ? api.createPurchaseBill(payload()) : api.updatePurchaseBill(bill!.id, payload())), (saved) => {
        fill(saved);
        if (isNew) navigate(`${BILL_ROUTE}/${saved.id}`, { replace: true });
      });
  }
  const setRow = (i: number, patch: Partial<Row>) => setRows(rows.map((r, j) => (j === i ? { ...r, ...patch } : r)));
  const half = (v: number) => r2(v / 2);
  const grnLink = (gid: string, number: string) => (can('goods-receipts', 'read') ? <Link to={`${GRN_ROUTE}/${gid}`}>{number}</Link> : number);
  const shown = bill && !editable
    ? { gross: bill.grossTotal, discount: bill.discountTotal, sub: bill.subTotal, taxable: bill.taxableTotal, tax: bill.taxTotal,
      roundOff: bill.roundOff, grand: bill.grandTotal }
    : t;

  return (
    <>
      <p className="crumbs"><Link to={BILL_ROUTE}>Purchase bills</Link> › {isNew ? 'New' : bill?.number ?? '…'}</p>
      <div className="page-head">
        <h1>{isNew ? 'New purchase bill' : bill?.number ?? 'Purchase bill'} {bill && <DocPill status={bill.status} />}</h1>
        {bill && (
          <div className="row-actions">
            {bill.status === 'Draft' && can(PAGE, 'update') && (
              <button disabled={busy} onClick={() => act('Submitted. The bill is booked.', () => api.submitPurchaseBill(bill.id), fill)}>Submit</button>
            )}
            {bill.status === 'Draft' && can(PAGE, 'delete') && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Delete draft ${bill.number}?`)
                && act('Deleted.', () => api.deletePurchaseBill(bill.id), () => navigate(BILL_ROUTE))}>Delete draft</button>
            )}
            {bill.status === 'Submitted' && can(PAGE, 'delete') && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Cancel ${bill.number}? Its quantities can be billed again.`)
                && act('Cancelled. The quantities can be billed again.', () => api.cancelPurchaseBill(bill.id), fill)}>Cancel bill</button>
            )}
            {bill.status === 'Submitted' && can('debit-notes', 'write') && bill.lines.some((l) => l.amount > l.debitedAmount) && (
              <Link className="button" to={`${DEBIT_NOTE_ROUTE}/new?kind=Rate%20Difference&vendorId=${bill.vendorId}&billId=${bill.id}`}>Debit note</Link>
            )}
          </div>
        )}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      {notice && <p role="status" className="ok">{notice}</p>}
      {bill?.status === 'Submitted' && <DocumentMoney kind="purchase-bill" id={bill.id} partyId={bill.vendorId} />}

      <form className="card" onSubmit={save} aria-label="Purchase bill">
        <fieldset disabled={!editable || busy} className="form-grid">
          <label>Vendor
            {editable && isNew ? (
              <select aria-label="Vendor" required value={form.vendorId} onChange={(e) => setForm({ ...form, vendorId: e.target.value })}>
                <option value="">Choose…</option>
                {vendors.map((v) => <option key={v.id} value={v.id}>{v.name}</option>)}
              </select>
            ) : <span>{bill?.vendorName ?? vendor?.name ?? '—'}</span>}
            {(bill?.vendorTaxId ?? vendor?.taxId) && <span className="hint">GSTIN {bill?.vendorTaxId ?? vendor?.taxId}</span>}
          </label>
          <label>Vendor invoice no.<input required maxLength={50} value={form.vendorInvoiceNo}
            onChange={(e) => setForm({ ...form, vendorInvoiceNo: e.target.value })} /></label>
          <label>Vendor invoice date<input type="date" required max={form.billDate || today()} value={form.vendorInvoiceDate}
            onChange={(e) => setForm({ ...form, vendorInvoiceDate: e.target.value })} /></label>
          <label>Bill date<input type="date" required max={today()} value={form.billDate} onChange={(e) => setForm({ ...form, billDate: e.target.value })} /></label>
          <label>Due date<input type="date" min={form.vendorInvoiceDate} value={form.dueDate} onChange={(e) => setForm({ ...form, dueDate: e.target.value })} />
            {editable && !form.dueDate && <span className="hint">
              {vendor?.paymentTermsDays ? `Blank = invoice date + ${vendor.paymentTermsDays} days` : 'Blank = no due date'}</span>}
          </label>
        </fieldset>

        <div className="table-wrap">
          <table aria-label="Items" className="lines">
            <thead>
              <tr><th>GRN</th><th>Item</th><th className="num">To bill</th><th className="num">Quantity</th><th className="num">Rate</th>
                <th className="num">Disc %</th><th className="num">GST %</th><th className="num">Amount</th></tr>
            </thead>
            <tbody>
              {editable ? rows.map((r, i) => (
                <tr key={r.goodsReceiptLineId}>
                  <td>{grnLink(r.goodsReceiptId, r.grnNumber)}<span className="hint"> · {r.poNumber}</span></td>
                  <td>{r.sku} · {r.name}</td>
                  <td className="num">{num.format(r.pending)} {r.uom ?? ''}</td>
                  <td className="num"><input aria-label={`Quantity ${r.sku} ${r.grnNumber}`} type="number" min={0} max={r.pending} step={1}
                    value={r.quantity} onChange={(e) => setRow(i, { quantity: e.target.value })} /></td>
                  <td className="num"><input aria-label={`Rate ${r.sku} ${r.grnNumber}`} type="number" min={0} step="0.01" required value={r.rate}
                    onChange={(e) => setRow(i, { rate: e.target.value })} />
                    {n(r.rate) !== r.poRate && <span className="hint">P.O. {inr.format(r.poRate)}</span>}</td>
                  <td className="num"><input aria-label={`Discount ${r.sku} ${r.grnNumber}`} type="number" min={0} max={100} step="0.01" value={r.discountPercent}
                    onChange={(e) => setRow(i, { discountPercent: e.target.value })} /></td>
                  <td className="num"><input aria-label={`GST ${r.sku} ${r.grnNumber}`} type="number" min={0} max={100} step="0.01" value={r.taxRate}
                    onChange={(e) => setRow(i, { taxRate: e.target.value })} /></td>
                  <td className="num">{inr.format(n(r.quantity) > 0 ? lineAmount(r) : 0)}</td>
                </tr>
              )) : bill?.lines.map((l) => (
                <tr key={l.id}>
                  <td>{grnLink(l.goodsReceiptId, l.grnNumber)}<span className="hint"> · {l.poNumber}</span></td>
                  <td>{l.sku} · {l.productName}</td>
                  <td className="num">{num.format(l.acceptedQty)} {l.uom ?? ''}</td><td className="num">{num.format(l.quantity)}</td>
                  <td className="num">{inr.format(l.rate)}</td><td className="num">{l.discountPercent}</td><td className="num">{l.taxRate}</td>
                  <td className="num">{inr.format(l.amount)}</td>
                </tr>
              ))}
            </tbody>
          </table>
          {editable && form.vendorId && rows.length === 0 && (
            <p className="hint">Nothing to bill for this vendor: only accepted quantities of inspected GRNs can be billed.</p>
          )}
        </div>

        <fieldset disabled={!editable || busy} className="form-grid">
          <h3>Charges</h3>
          <label>Freight<input type="number" min={0} step="0.01" value={form.freight} onChange={(e) => setForm({ ...form, freight: e.target.value })} /></label>
          <label>Packing &amp; forwarding<input type="number" min={0} step="0.01" value={form.packingForwarding}
            onChange={(e) => setForm({ ...form, packingForwarding: e.target.value })} /></label>
          <label>Insurance<input type="number" min={0} step="0.01" value={form.insurance} onChange={(e) => setForm({ ...form, insurance: e.target.value })} /></label>
          <label>Other charges (no GST)<input type="number" min={0} step="0.01" value={form.otherCharges}
            onChange={(e) => setForm({ ...form, otherCharges: e.target.value })} /></label>
          <label className="span-all">Remarks<input maxLength={500} value={form.remarks} onChange={(e) => setForm({ ...form, remarks: e.target.value })} /></label>
        </fieldset>

        <table className="totals" aria-label="Totals">
          <tbody>
            <tr><th>Gross</th><td className="num">{inr.format(shown.gross)}</td></tr>
            <tr><th>Discount</th><td className="num">{inr.format(shown.discount)}</td></tr>
            <tr><th>Taxable total</th><td className="num">{inr.format(shown.taxable)}</td></tr>
            {bill && !editable ? (bill.isInterState
              ? <tr><th>IGST</th><td className="num">{inr.format(bill.taxTotal)}</td></tr>
              : <>
                <tr><th>CGST</th><td className="num">{inr.format(half(bill.taxTotal))}</td></tr>
                <tr><th>SGST</th><td className="num">{inr.format(r2(bill.taxTotal - half(bill.taxTotal)))}</td></tr>
              </>)
              : <tr><th>GST</th><td className="num">{inr.format(shown.tax)}</td></tr>}
            <tr><th>Other charges</th><td className="num">{inr.format(n(form.otherCharges))}</td></tr>
            <tr><th>Round off</th><td className="num">{inr.format(shown.roundOff)}</td></tr>
            <tr className="grand"><th>Grand total</th><td className="num">{inr.format(shown.grand)}</td></tr>
          </tbody>
        </table>
        {bill && !editable && <p className="hint">{bill.amountInWords}</p>}

        {editable && (
          <div className="actions">
            <button disabled={busy || !form.vendorId}>{busy ? 'Saving…' : 'Save draft'}</button>
            <span className="hint">Match the vendor's invoice: rates, discount and GST start from the purchase order.</span>
          </div>
        )}
      </form>

      {bill && bill.debitNotes.length > 0 && (
        <section className="card">
          <h2>Debit notes</h2>
          <ul className="doc-links">
            {bill.debitNotes.map((d) => (
              <li key={d.id}>
                {can('debit-notes', 'read') ? <Link to={`${DEBIT_NOTE_ROUTE}/${d.id}`}>{d.number}</Link> : d.number} · {fmtDate(d.date)}
                {' '}· {d.detail} · {inr.format(d.amount)} · <DocPill status={d.status} />
              </li>
            ))}
          </ul>
        </section>
      )}

    </>
  );
}
