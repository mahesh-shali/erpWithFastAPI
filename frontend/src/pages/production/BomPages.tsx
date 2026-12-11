import { useCallback, useEffect, useMemo, useState, type FormEvent } from 'react';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import { api, type Bom, type BomSummary, type PagedResult, type Process, type UpsertBom } from '../../api/client';
import { usePermissions } from '../../auth/PermissionsContext';
import { errorText, inr, num, rate } from '../inventory/format';
import { DocPill, Pager, useDocAction, useSalesLookups } from '../sales/shared';

const PAGE = 'bill-of-materials';
export const BOM_ROUTE = '/production/bom';

const r2 = (v: number) => Math.round((v + Number.EPSILON) * 100) / 100;
/** Same maths as BomService.LineAmount / OperationCost: change both together. */
export const bomLineAmount = (qty: number, scrapPercent: number, standardCost: number) => r2(qty * (1 + scrapPercent / 100) * standardCost);
export const bomOperationCost = (setup: number, cycle: number, outputQty: number, hourlyRate: number) =>
  r2(((setup + cycle * outputQty) * hourlyRate) / 60);

/** Production › Engineering › Bill of Materials: every revision of every item's BOM. */
export function BomsPage() {
  const { can } = usePermissions();
  const [f, setF] = useState({ status: '', search: '', page: 1 });
  const [search, setSearch] = useState('');
  const [data, setData] = useState<PagedResult<BomSummary> | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => { const t = setTimeout(() => setF((x) => (x.search === search ? x : { ...x, search, page: 1 })), 300); return () => clearTimeout(t); }, [search]);
  useEffect(() => {
    let alive = true;
    api.boms(f.page, { status: f.status || undefined, search: f.search || undefined })
      .then((d) => alive && setData(d)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [f]);

  return (
    <>
      <div className="page-head">
        <h1>Bills of materials</h1>
        {can(PAGE, 'write') && <Link className="button" to={`${BOM_ROUTE}/new`}>New BOM</Link>}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      <div className="card toolbar">
        <label className="grow">Search<input type="search" placeholder="Item SKU or name" value={search} onChange={(e) => setSearch(e.target.value)} /></label>
        <label>Status
          <select aria-label="Status filter" value={f.status} onChange={(e) => setF({ ...f, status: e.target.value, page: 1 })}>
            <option value="">All</option><option>Draft</option><option>Active</option><option>Obsolete</option>
          </select>
        </label>
      </div>
      <div className="card table-wrap">
        <table aria-label="Bills of materials">
          <thead>
            <tr><th>Item</th><th>Type</th><th className="num">Rev.</th><th>Status</th><th className="num">Batch</th><th className="num">Components</th>
              <th className="num">Steps</th><th className="num">Cost / unit</th></tr>
          </thead>
          <tbody>
            {data?.items.map((b) => (
              <tr key={b.id}>
                <td><Link to={`${BOM_ROUTE}/${b.id}`}>{b.sku} · {b.productName}</Link></td><td>{b.itemType}</td>
                <td className="num">{b.revision}</td><td><DocPill status={b.status} /></td><td className="num">{num.format(b.outputQuantity)}</td>
                <td className="num">{b.components}</td><td className="num">{b.operations}</td><td className="num">{rate.format(b.costPerUnit)}</td>
              </tr>
            ))}
          </tbody>
        </table>
        {data && data.items.length === 0 && <p className="hint">No bills of materials yet.</p>}
        {data && <Pager page={f.page} total={data.total} pageSize={data.pageSize} onPage={(page) => setF({ ...f, page })} />}
        <p className="hint">Costs are estimates: components at their standard cost, processes at their hourly rate.</p>
      </div>
    </>
  );
}

interface LineForm { productId: string; quantity: string; scrapPercent: string; remarks: string }
interface OpForm { sequence: string; processId: string; setupMinutes: string; cycleMinutes: string; remarks: string }

/**
 * /production/bom/new[?productId=] and /:id. Only a draft is edited; Activate makes it the item's BOM (the previous active
 * revision becomes obsolete); New revision copies any revision into a draft.
 */
export function BomPage() {
  const { id } = useParams();
  const isNew = !id || id === 'new';
  const [query] = useSearchParams();
  const navigate = useNavigate();
  const { can } = usePermissions();
  const { items, lookupError } = useSalesLookups({ items: true });
  const [processes, setProcesses] = useState<Process[]>([]);
  const [bom, setBom] = useState<Bom | null>(null);
  const [form, setForm] = useState({ productId: query.get('productId') ?? '', outputQuantity: '1', remarks: '' });
  const [lines, setLines] = useState<LineForm[]>([{ productId: '', quantity: '1', scrapPercent: '0', remarks: '' }]);
  const [ops, setOps] = useState<OpForm[]>([]);
  const { busy, error, setError, notice, act } = useDocAction();

  const fill = useCallback((b: Bom) => {
    setBom(b);
    setForm({ productId: b.productId, outputQuantity: String(b.outputQuantity), remarks: b.remarks ?? '' });
    setLines(b.lines.map((l) => ({ productId: l.productId, quantity: String(l.quantity), scrapPercent: String(l.scrapPercent), remarks: l.remarks ?? '' })));
    setOps(b.operations.map((o) => ({ sequence: String(o.sequence), processId: o.processId, setupMinutes: String(o.setupMinutes),
      cycleMinutes: String(o.cycleMinutes), remarks: o.remarks ?? '' })));
  }, []);
  useEffect(() => { if (!isNew) api.bom(id!).then(fill).catch((e) => setError(errorText(e))); }, [id, isNew, fill, setError]);
  useEffect(() => { api.processes().then(setProcesses).catch(() => undefined); }, []);

  const editable = isNew ? can(PAGE, 'write') : bom?.status === 'Draft' && can(PAGE, 'update');
  const itemById = useMemo(() => new Map(items.map((i) => [i.id, i])), [items]);
  const processById = useMemo(() => new Map(processes.map((p) => [p.id, p])), [processes]);
  const outputQty = Number(form.outputQuantity) || 1;

  // Live costs while editing; the saved document's own figures once it is no longer editable.
  const lineAmount = (l: LineForm, i: number) => (editable
    ? bomLineAmount(Number(l.quantity) || 0, Number(l.scrapPercent) || 0, itemById.get(l.productId)?.standardCost ?? 0)
    : bom?.lines[i]?.amount ?? 0);
  const opCost = (o: OpForm, i: number) => (editable
    ? bomOperationCost(Number(o.setupMinutes) || 0, Number(o.cycleMinutes) || 0, outputQty, processById.get(o.processId)?.hourlyRate ?? 0)
    : bom?.operations[i]?.cost ?? 0);
  const material = r2(lines.reduce((s, l, i) => s + lineAmount(l, i), 0));
  const process = r2(ops.reduce((s, o, i) => s + opCost(o, i), 0));

  const payload = (): UpsertBom => ({
    productId: form.productId, outputQuantity: Number(form.outputQuantity) || null, remarks: form.remarks.trim() || null,
    lines: lines.filter((l) => l.productId).map((l) => ({ productId: l.productId, quantity: Number(l.quantity), scrapPercent: Number(l.scrapPercent) || 0,
      remarks: l.remarks.trim() || null })),
    operations: ops.filter((o) => o.processId).map((o) => ({ sequence: Number(o.sequence), processId: o.processId,
      setupMinutes: Number(o.setupMinutes) || 0, cycleMinutes: Number(o.cycleMinutes) || 0, remarks: o.remarks.trim() || null })),
  });

  async function save(e: FormEvent) {
    e.preventDefault();
    await act('Draft saved.', () => (isNew ? api.createBom(payload()) : api.updateBom(bom!.id, payload())), (saved) => {
      fill(saved);
      if (isNew) navigate(`${BOM_ROUTE}/${saved.id}`, { replace: true });
    });
  }

  const setLine = (i: number, patch: Partial<LineForm>) => setLines(lines.map((l, j) => (j === i ? { ...l, ...patch } : l)));
  const setOp = (i: number, patch: Partial<OpForm>) => setOps(ops.map((o, j) => (j === i ? { ...o, ...patch } : o)));
  const nextSeq = () => String((ops.reduce((m, o) => Math.max(m, Number(o.sequence) || 0), 0) || 0) + 10);
  const parents = items.filter((i) => i.itemType === 'Finished Good' || i.itemType === 'Semi-Finished');

  return (
    <>
      <p className="crumbs"><Link to={BOM_ROUTE}>Bills of materials</Link> › {isNew ? 'New' : bom ? `${bom.sku} rev. ${bom.revision}` : '…'}</p>
      <div className="page-head">
        <h1>{isNew ? 'New bill of materials' : bom ? `${bom.sku} · ${bom.productName} · rev. ${bom.revision}` : 'Bill of materials'}{' '}
          {bom && <DocPill status={bom.status} />}</h1>
        {bom && (
          <div className="row-actions">
            {bom.status === 'Draft' && can(PAGE, 'update') && (
              <button disabled={busy} onClick={() => act('Activated: work orders now use this revision.', () => api.activateBom(bom.id), fill)}>Activate</button>
            )}
            {bom.status !== 'Draft' && can(PAGE, 'write') && !bom.revisions.some((r) => r.status === 'Draft') && (
              <button disabled={busy} onClick={() => act('New revision started.', () => api.reviseBom(bom.id), (b) => { fill(b); navigate(`${BOM_ROUTE}/${b.id}`); })}>
                New revision</button>
            )}
            {bom.status === 'Active' && can(PAGE, 'update') && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Make revision ${bom.revision} obsolete? The item will have no active BOM.`)
                && act('Made obsolete.', () => api.obsoleteBom(bom.id), fill)}>Make obsolete</button>
            )}
            {bom.status === 'Draft' && can(PAGE, 'delete') && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Delete draft revision ${bom.revision}?`)
                && act('Deleted.', () => api.deleteBom(bom.id), () => navigate(BOM_ROUTE))}>Delete draft</button>
            )}
          </div>
        )}
      </div>
      {(error || lookupError) && <p role="alert" className="error">{error ?? lookupError}</p>}
      {notice && <p role="status" className="ok">{notice}</p>}

      <form className="card" onSubmit={save} aria-label="Bill of materials">
        <fieldset disabled={!editable || busy} className="form-grid">
          {isNew ? (
            <label>Item
              <select aria-label="Item" required value={form.productId} onChange={(e) => setForm({ ...form, productId: e.target.value })}>
                <option value="">Choose a finished or semi-finished item…</option>
                {parents.map((i) => <option key={i.id} value={i.id}>{i.sku} · {i.name}</option>)}
              </select>
            </label>
          ) : <p className="span-all">{bom && <>{bom.itemType}{bom.uom ? ` · ${bom.uom}` : ''}</>}</p>}
          <label>Batch quantity<input type="number" min={0.0001} step="any" required value={form.outputQuantity}
            onChange={(e) => setForm({ ...form, outputQuantity: e.target.value })} /></label>
          <label className="span-all">Remarks<input maxLength={500} value={form.remarks} onChange={(e) => setForm({ ...form, remarks: e.target.value })} /></label>
          <p className="hint span-all">Component quantities and times are for one batch; work orders scale them to their quantity.</p>
        </fieldset>

        <h2>Components</h2>
        <div className="table-wrap">
          <table aria-label="Components" className="lines">
            <thead>
              <tr><th>#</th><th>Component</th><th className="num">Quantity</th><th className="num">Scrap %</th><th className="num">Std cost</th>
                <th className="num">Amount</th><th>Remarks</th>{editable && <th />}</tr>
            </thead>
            <tbody>
              {lines.map((l, i) => {
                const saved = !editable ? bom?.lines[i] : undefined;
                const item = itemById.get(l.productId);
                return (
                  <tr key={i}>
                    <td>{i + 1}</td>
                    <td>
                      {editable ? (
                        <select aria-label={`Component ${i + 1}`} required value={l.productId} onChange={(e) => setLine(i, { productId: e.target.value })}>
                          <option value="">Choose…</option>
                          {items.filter((x) => x.id !== form.productId).map((x) => <option key={x.id} value={x.id}>{x.sku} · {x.name}</option>)}
                          {l.productId && !item && bom?.lines[i] && <option value={l.productId}>{bom.lines[i].sku} · {bom.lines[i].name}</option>}
                        </select>
                      ) : <>{saved?.sku} · {saved?.name}</>}
                      {saved?.subAssemblyBomId && <> <Link to={`${BOM_ROUTE}/${saved.subAssemblyBomId}`} className="tag">Sub-assembly BOM</Link></>}
                    </td>
                    <td className="num">{editable ? <input aria-label={`Quantity ${i + 1}`} type="number" min={0.0001} step="any" required value={l.quantity}
                      onChange={(e) => setLine(i, { quantity: e.target.value })} /> : <>{num.format(Number(l.quantity))} {saved?.uom ?? ''}</>}</td>
                    <td className="num">{editable ? <input aria-label={`Scrap % ${i + 1}`} type="number" min={0} max={99.99} step="0.01" value={l.scrapPercent}
                      onChange={(e) => setLine(i, { scrapPercent: e.target.value })} /> : l.scrapPercent}</td>
                    <td className="num">{inr.format(saved?.standardCost ?? item?.standardCost ?? 0)}</td>
                    <td className="num">{inr.format(lineAmount(l, i))}</td>
                    <td>{editable ? <input aria-label={`Remarks ${i + 1}`} maxLength={200} value={l.remarks} onChange={(e) => setLine(i, { remarks: e.target.value })} />
                      : l.remarks || '—'}</td>
                    {editable && <td><button type="button" className="link danger" aria-label={`Remove component ${i + 1}`}
                      onClick={() => setLines(lines.filter((_, j) => j !== i))}>Remove</button></td>}
                  </tr>
                );
              })}
              {lines.length === 0 && <tr><td colSpan={8} className="hint">Add at least one component.</td></tr>}
            </tbody>
          </table>
        </div>
        {editable && <button type="button" className="link" onClick={() => setLines([...lines, { productId: '', quantity: '1', scrapPercent: '0', remarks: '' }])}>
          + Add component</button>}

        <h2>Routing</h2>
        <div className="table-wrap">
          <table aria-label="Routing" className="lines">
            <thead>
              <tr><th className="num">Seq.</th><th>Process</th><th className="num">Set-up (min)</th><th className="num">Cycle (min / unit)</th>
                <th className="num">Cost</th><th>Remarks</th>{editable && <th />}</tr>
            </thead>
            <tbody>
              {ops.map((o, i) => {
                const saved = !editable ? bom?.operations[i] : undefined;
                return (
                  <tr key={i}>
                    <td className="num">{editable ? <input aria-label={`Sequence ${i + 1}`} type="number" min={1} step={1} required value={o.sequence}
                      onChange={(e) => setOp(i, { sequence: e.target.value })} /> : o.sequence}</td>
                    <td>
                      {editable ? (
                        <select aria-label={`Process ${i + 1}`} required value={o.processId} onChange={(e) => setOp(i, { processId: e.target.value })}>
                          <option value="">Choose…</option>
                          {processes.filter((p) => p.isActive || p.id === o.processId).map((p) =>
                            <option key={p.id} value={p.id}>{p.code} · {p.name}{p.kind === 'Subcontract' ? ' (subcontract)' : ''}</option>)}
                        </select>
                      ) : <>{saved?.processCode} · {saved?.processName}</>}
                    </td>
                    <td className="num">{editable ? <input aria-label={`Set-up minutes ${i + 1}`} type="number" min={0} step="any" value={o.setupMinutes}
                      onChange={(e) => setOp(i, { setupMinutes: e.target.value })} /> : o.setupMinutes}</td>
                    <td className="num">{editable ? <input aria-label={`Cycle minutes ${i + 1}`} type="number" min={0} step="any" value={o.cycleMinutes}
                      onChange={(e) => setOp(i, { cycleMinutes: e.target.value })} /> : o.cycleMinutes}</td>
                    <td className="num">{inr.format(opCost(o, i))}</td>
                    <td>{editable ? <input aria-label={`Step remarks ${i + 1}`} maxLength={200} value={o.remarks} onChange={(e) => setOp(i, { remarks: e.target.value })} />
                      : o.remarks || '—'}</td>
                    {editable && <td><button type="button" className="link danger" aria-label={`Remove step ${i + 1}`}
                      onClick={() => setOps(ops.filter((_, j) => j !== i))}>Remove</button></td>}
                  </tr>
                );
              })}
              {ops.length === 0 && <tr><td colSpan={7} className="hint">No routing: only the components are costed.</td></tr>}
            </tbody>
          </table>
        </div>
        {editable && <button type="button" className="link" onClick={() => setOps([...ops, { sequence: nextSeq(), processId: '', setupMinutes: '0', cycleMinutes: '0', remarks: '' }])}>
          + Add step</button>}

        <section className="stats" aria-label="Estimated cost">
          <div className="card stat"><span>Materials</span><strong>{inr.format(material)}</strong></div>
          <div className="card stat"><span>Processes</span><strong>{inr.format(process)}</strong></div>
          <div className="card stat"><span>Batch of {num.format(outputQty)}</span><strong>{inr.format(r2(material + process))}</strong></div>
          <div className="card stat"><span>Per unit</span><strong>{rate.format(r2((material + process) / outputQty))}</strong></div>
        </section>

        {editable && (
          <div className="actions">
            <button disabled={busy}>{busy ? 'Saving…' : 'Save draft'}</button>
            <span className="hint">Work orders use a BOM only once it is activated.</span>
          </div>
        )}
      </form>

      {bom && bom.revisions.length > 1 && (
        <section className="card" aria-label="Revisions">
          <h2>Revisions</h2>
          <ul>
            {bom.revisions.map((r) => (
              <li key={r.id}>{r.id === bom.id ? <strong>Rev. {r.revision}</strong> : <Link to={`${BOM_ROUTE}/${r.id}`}>Rev. {r.revision}</Link>}{' '}
                <DocPill status={r.status} /></li>
            ))}
          </ul>
        </section>
      )}
    </>
  );
}
