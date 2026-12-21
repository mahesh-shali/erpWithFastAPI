import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { Link, useParams } from 'react-router-dom';
import { api, type GoodsReceipt, type GoodsReceiptSummary, type PagedResult } from '../../api/client';
import { REASON_LIST_ID, RejectionReasonList } from '../../components/MasterSuggestions';
import { usePermissions } from '../../auth/PermissionsContext';
import { errorText, fmtDate, num } from '../inventory/format';
import { DocPill, Pager, useDocAction } from '../sales/shared';
import { GRN_ROUTE, INSPECTION_ROUTE, PURCHASE_ORDER_ROUTE, SCN_ROUTE } from '../purchase/routes';

const PAGE = 'incoming-inspection';

/** Inspection › Incoming › Incoming Inspection: submitted GRNs waiting for (or done with) quality inspection. */
export function IncomingInspectionsPage() {
  const [f, setF] = useState({ status: 'Pending', search: '', page: 1 });
  const [search, setSearch] = useState('');
  const [data, setData] = useState<PagedResult<GoodsReceiptSummary> | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => { const t = setTimeout(() => setF((x) => (x.search === search ? x : { ...x, search, page: 1 })), 300); return () => clearTimeout(t); }, [search]);
  useEffect(() => {
    let alive = true;
    api.incomingInspections(f).then((d) => alive && setData(d)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [f]);

  return (
    <>
      <div className="page-head"><h1>Incoming inspection</h1></div>
      {error && <p role="alert" className="error">{error}</p>}
      <div className="card toolbar">
        <label>Show
          <select aria-label="Inspection" value={f.status} onChange={(e) => setF({ ...f, status: e.target.value, page: 1 })}>
            <option value="Pending">To inspect</option><option value="Inspected">Inspected</option><option value="">All</option>
          </select>
        </label>
        <label className="grow">Search<input type="search" placeholder="GRN or P.O. number, vendor or their DC / invoice no." value={search}
          onChange={(e) => setSearch(e.target.value)} /></label>
      </div>
      <div className="card table-wrap">
        <table aria-label="Goods received notes to inspect">
          <thead>
            <tr><th>GRN</th><th>Date</th><th>Purchase order</th><th>Vendor</th><th className="num">Received</th>
              <th className="num">Accepted</th><th className="num">Rejected</th><th>Inspection</th></tr>
          </thead>
          <tbody>
            {data?.items.map((g) => (
              <tr key={g.id}>
                <td><Link to={`${INSPECTION_ROUTE}/${g.id}`}>{g.number}</Link></td>
                <td>{fmtDate(g.grnDate)}</td><td>{g.poNumber}</td><td>{g.vendorName}</td>
                <td className="num">{num.format(g.totalQty)}</td>
                <td className="num">{g.inspectionStatus === 'Inspected' ? num.format(g.acceptedQty) : '—'}</td>
                <td className="num">{g.inspectionStatus === 'Inspected' ? num.format(g.rejectedQty) : '—'}</td>
                <td><DocPill status={g.inspectionStatus} /></td>
              </tr>
            ))}
          </tbody>
        </table>
        {data && data.items.length === 0 && <p className="hint">{f.status === 'Pending' ? 'Nothing is waiting for inspection.' : 'No goods received notes found.'}</p>}
        {data && <Pager page={f.page} total={data.total} pageSize={data.pageSize} onPage={(page) => setF({ ...f, page })} />}
      </div>
    </>
  );
}

/** accepted = '' while not entered; rejected is what is left of the received quantity. */
interface Row { id: string; sku: string; name: string; uom: string | null; received: number; accepted: string; reason: string }

const rowsFor = (g: GoodsReceipt): Row[] => g.lines.map((l) => ({
  id: l.id, sku: l.sku, name: l.productName, uom: l.uom, received: l.quantity,
  // Not inspected yet: start from "all accepted".
  accepted: String(g.inspectionStatus === 'Inspected' ? l.acceptedQty : l.quantity), reason: l.rejectionReason ?? '',
}));

/** /inspection/incoming/:id: accepted and rejected quantity per line of a submitted GRN, with a reason for rejections. */
export function IncomingInspectionPage() {
  const { id } = useParams();
  const { can } = usePermissions();
  const [grn, setGrn] = useState<GoodsReceipt | null>(null);
  const [rows, setRows] = useState<Row[]>([]);
  const [remarks, setRemarks] = useState('');
  const { busy, error, setError, notice, act } = useDocAction();

  const fill = useCallback((g: GoodsReceipt) => { setGrn(g); setRows(rowsFor(g)); setRemarks(g.inspectionRemarks ?? ''); }, []);
  useEffect(() => {
    // A late answer (e.g. the dev double run, or a quick switch of GRN) must not wipe what the user has typed since.
    let current = true;
    api.incomingInspection(id!).then((g) => { if (current) fill(g); }).catch((e) => { if (current) setError(errorText(e)); });
    return () => { current = false; };
  }, [id, fill, setError]);

  const liveNote = grn?.creditNotes.find((n) => n.status !== 'Cancelled');
  const editable = !!grn && grn.status === 'Submitted' && !liveNote && can(PAGE, 'write');
  const rejected = (r: Row) => r.received - (Number(r.accepted) || 0);
  const pendingCredit = grn?.inspectionStatus === 'Inspected' && grn.status === 'Submitted'
    && grn.lines.some((l) => l.acceptedQty > l.creditedQty);

  async function save(e: FormEvent) {
    e.preventDefault();
    const bad = rows.find((r) => r.accepted === '' || Number(r.accepted) < 0 || Number(r.accepted) > r.received);
    if (bad) { setError(`${bad.sku}: accepted must be between 0 and ${bad.received}.`); return; }
    const noReason = rows.find((r) => rejected(r) > 0 && !r.reason.trim());
    if (noReason) { setError(`${noReason.sku}: give the reason for the rejection.`); return; }
    await act('Inspection saved.', () => api.recordInspection(grn!.id, {
      remarks: remarks.trim() || null,
      lines: rows.map((r) => ({ goodsReceiptLineId: r.id, acceptedQty: Number(r.accepted), rejectedQty: rejected(r),
        rejectionReason: rejected(r) > 0 ? r.reason.trim() : null })),
    }), fill);
  }
  const setRow = (i: number, patch: Partial<Row>) => setRows((all) => all.map((r, j) => (j === i ? { ...r, ...patch } : r)));

  return (
    <>
      <p className="crumbs"><Link to={INSPECTION_ROUTE}>Incoming inspection</Link> › {grn?.number ?? '…'}</p>
      <div className="page-head">
        <h1>Inspect {grn?.number ?? 'goods received note'} {grn && <DocPill status={grn.inspectionStatus} />}</h1>
        {pendingCredit && can('store-credit-notes', 'write') && (
          <div className="row-actions"><Link className="button" to={`${SCN_ROUTE}/new?grnId=${grn!.id}`}>Credit to store</Link></div>
        )}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      {notice && <p role="status" className="ok">{notice}</p>}

      {grn && (
        <form className="card" onSubmit={save} aria-label="Inspection">
          <dl className="facts">
            <div><dt>GRN</dt><dd>{can('goods-receipts', 'read') ? <Link to={`${GRN_ROUTE}/${grn.id}`}>{grn.number}</Link> : grn.number} · {fmtDate(grn.grnDate)}</dd></div>
            <div><dt>Purchase order</dt><dd>{can('purchase-orders', 'read')
              ? <Link to={`${PURCHASE_ORDER_ROUTE}/${grn.purchaseOrderId}`}>{grn.poNumber}</Link> : grn.poNumber}</dd></div>
            <div><dt>Vendor</dt><dd>{grn.vendorName}</dd></div>
            <div><dt>Vendor DC / invoice</dt><dd>{grn.vendorDocNo ?? '—'}</dd></div>
            {grn.inspectedAt && <div><dt>Inspected</dt><dd>{grn.inspectedBy ?? '—'} · {fmtDate(grn.inspectedAt.slice(0, 10))}</dd></div>}
          </dl>
          {grn.status !== 'Submitted' && <p className="hint">This GRN is {grn.status.toLowerCase()}; {grn.status === 'Draft' ? 'submit it before inspecting.' : 'it can no longer be inspected.'}</p>}
          {liveNote && <p className="hint">Store credit note {liveNote.number} is raised against this GRN; cancel or delete it to change the inspection.</p>}

          <div className="table-wrap">
            <table aria-label="Inspection results" className="lines">
              <thead>
                <tr><th>#</th><th>Item</th><th className="num">Received</th><th className="num">Accepted</th><th className="num">Rejected</th>
                  <th>Reason for rejection</th></tr>
              </thead>
              <tbody>
                {rows.map((r, i) => (
                  <tr key={r.id}>
                    <td>{i + 1}</td><td>{r.sku} · {r.name}</td><td className="num">{num.format(r.received)} {r.uom ?? ''}</td>
                    <td className="num">{editable
                      ? <input aria-label={`Accepted ${r.sku}`} type="number" min={0} max={r.received} step={1} value={r.accepted}
                        onChange={(e) => setRow(i, { accepted: e.target.value })} />
                      : num.format(Number(r.accepted))}</td>
                    <td className="num">{num.format(Math.max(0, rejected(r)))}</td>
                    <td>{editable
                      ? <input aria-label={`Reason ${r.sku}`} list={REASON_LIST_ID} maxLength={200} disabled={rejected(r) <= 0} value={rejected(r) > 0 ? r.reason : ''}
                        onChange={(e) => setRow(i, { reason: e.target.value })} />
                      : (r.reason || '—')}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          {editable && <RejectionReasonList />}
          <fieldset disabled={!editable || busy} className="form-grid">
            <label className="span-all">Remarks<input maxLength={500} value={remarks} onChange={(e) => setRemarks(e.target.value)} /></label>
          </fieldset>
          {editable && (
            <div className="actions">
              <button disabled={busy}>{busy ? 'Saving…' : grn.inspectionStatus === 'Inspected' ? 'Update inspection' : 'Save inspection'}</button>
              <span className="hint">Accepted quantities go into stores with a Store Credit Note.</span>
            </div>
          )}
        </form>
      )}
    </>
  );
}
