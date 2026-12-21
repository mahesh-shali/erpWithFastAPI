import { useEffect, useState, type FormEvent } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { api, type ExpenseBill, type ExpenseBillSummary, type PagedResult, type Vendor } from '../../api/client';
import { usePermissions } from '../../auth/PermissionsContext';
import { errorText, fmtDate, inr, today } from '../inventory/format';
import { DocPill, Pager, useDocAction } from '../sales/shared';
import { DocumentMoney } from './DocumentMoney';
import { EXPENSE_BILL_ROUTE, EXPENSE_HEADS, PlanNeeded, n, r2, useAccounts } from './shared';

const PAGE = 'expense-bills';
const pill = (status: string) => <DocPill status={status} label={status === 'Submitted' ? 'Booked' : status} />;

/** Accounts › Payments › Expense Bills: rent, electricity, services: vendors' bills without a purchase order. */
export function ExpenseBillsPage() {
  const { can } = usePermissions();
  const { canRecord, accountsError } = useAccounts();
  const [f, setF] = useState({ status: '', search: '', page: 1 });
  const [search, setSearch] = useState('');
  const [data, setData] = useState<PagedResult<ExpenseBillSummary> | null>(null);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => { const t = setTimeout(() => setF((x) => (x.search === search ? x : { ...x, search, page: 1 })), 300); return () => clearTimeout(t); }, [search]);
  useEffect(() => {
    let alive = true;
    api.expenseBills(f).then((d) => alive && setData(d)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [f]);

  return (
    <>
      <div className="page-head">
        <h1>Expense bills</h1>
        {canRecord && can(PAGE, 'write') && <Link className="button" to={`${EXPENSE_BILL_ROUTE}/new`}>New expense bill</Link>}
      </div>
      {(error ?? accountsError) && <p role="alert" className="error">{error ?? accountsError}</p>}
      {canRecord === false && <PlanNeeded />}
      <div className="card toolbar">
        <label>Status
          <select aria-label="Status" value={f.status} onChange={(e) => setF({ ...f, status: e.target.value, page: 1 })}>
            <option value="">All</option><option value="Submitted">Booked</option><option>Cancelled</option>
          </select>
        </label>
        <label className="grow">Search<input type="search" placeholder="Number, vendor, bill no. or expense" value={search} onChange={(e) => setSearch(e.target.value)} /></label>
      </div>
      <div className="card table-wrap">
        <table aria-label="Expense bills">
          <thead>
            <tr><th>Number</th><th>Date</th><th>Vendor</th><th>Vendor bill no.</th><th>Expense</th><th>Due</th><th className="num">Amount</th><th className="num">To pay</th><th>Status</th></tr>
          </thead>
          <tbody>
            {data?.items.map((b) => (
              <tr key={b.id}>
                <td><Link to={`${EXPENSE_BILL_ROUTE}/${b.id}`}>{b.number}</Link></td><td>{fmtDate(b.billDate)}</td><td>{b.vendorName}</td><td>{b.vendorBillNo}</td>
                <td>{b.head}</td><td>{fmtDate(b.dueDate)}</td><td className="num">{inr.format(b.grandTotal)}</td>
                <td className="num">{b.status !== 'Submitted' ? '—' : b.outstanding > 0 ? inr.format(b.outstanding) : 'Paid'}</td><td>{pill(b.status)}</td>
              </tr>
            ))}
          </tbody>
        </table>
        {data && data.items.length === 0 && <p className="hint">No expense bills found. Goods bought on a purchase order are billed under Purchase › Bills.</p>}
        {data && <Pager page={f.page} total={data.total} pageSize={data.pageSize} onPage={(page) => setF({ ...f, page })} />}
      </div>
    </>
  );
}

export function ExpenseBillPage() {
  const { id } = useParams();
  return !id || id === 'new' ? <NewBill /> : <BillDetails key={id} id={id} />;
}

const emptyLine = { description: '', sacCode: '', amount: '', taxRate: '18' };
const lineTax = (l: { amount: string; taxRate: string }) => r2(r2(n(l.amount)) * r2(n(l.taxRate)) / 100);

function NewBill() {
  const navigate = useNavigate();
  const { canRecord, accountsError } = useAccounts();
  const [vendors, setVendors] = useState<Vendor[]>([]);
  const [form, setForm] = useState({ vendorId: '', head: '', vendorBillNo: '', vendorBillDate: today(), billDate: today(), dueDate: '', remarks: '' });
  const [lines, setLines] = useState([emptyLine]);
  const { busy, error, setError, act } = useDocAction();
  useEffect(() => {
    let alive = true;
    api.lookupVendors().then((v) => alive && setVendors(v)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [setError]);

  const vendor = vendors.find((v) => v.id === form.vendorId);
  const set = (k: keyof typeof form) => (e: { target: { value: string } }) => setForm({ ...form, [k]: e.target.value });
  const setLine = (i: number, patch: Partial<typeof emptyLine>) => setLines(lines.map((l, j) => (j === i ? { ...l, ...patch } : l)));
  const sub = r2(lines.reduce((s, l) => s + r2(n(l.amount)), 0));
  const tax = r2(lines.reduce((s, l) => s + lineTax(l), 0));
  const grand = Math.round(r2(sub + tax));

  async function save(e: FormEvent) {
    e.preventDefault();
    await act('Booked.', () => api.createExpenseBill({
      vendorId: form.vendorId, head: form.head.trim(), billDate: form.billDate, vendorBillNo: form.vendorBillNo.trim(), vendorBillDate: form.vendorBillDate,
      dueDate: form.dueDate || null, remarks: form.remarks.trim() || null,
      lines: lines.map((l) => ({ description: l.description.trim(), sacCode: l.sacCode.trim() || null, amount: n(l.amount), taxRate: n(l.taxRate) })),
    }), (b) => navigate(`${EXPENSE_BILL_ROUTE}/${b.id}`, { replace: true }));
  }

  return (
    <>
      <p className="crumbs"><Link to={EXPENSE_BILL_ROUTE}>Expense bills</Link> › New</p>
      <h1>New expense bill</h1>
      {(error ?? accountsError) && <p role="alert" className="error">{error ?? accountsError}</p>}
      {canRecord === false ? <PlanNeeded /> : (
        <form className="card" onSubmit={save} aria-label="Expense bill">
          <fieldset disabled={busy} className="form-grid">
            <label>Vendor
              <select aria-label="Vendor" required value={form.vendorId} onChange={set('vendorId')}>
                <option value="">Choose…</option>{vendors.map((v) => <option key={v.id} value={v.id}>{v.name}</option>)}
              </select>
            </label>
            <label>Expense<input required minLength={2} maxLength={100} list="expense-heads" placeholder="e.g. Rent" value={form.head} onChange={set('head')} /></label>
            <datalist id="expense-heads">{EXPENSE_HEADS.map((h) => <option key={h} value={h} />)}</datalist>
            <label>Vendor bill no.<input required maxLength={50} value={form.vendorBillNo} onChange={set('vendorBillNo')} /></label>
            <label>Vendor bill date<input type="date" required max={today()} value={form.vendorBillDate} onChange={set('vendorBillDate')} /></label>
            <label>Booked on<input type="date" required max={today()} value={form.billDate} onChange={set('billDate')} /></label>
            <label>Due date<input type="date" min={form.vendorBillDate} value={form.dueDate} onChange={set('dueDate')} />
              {!form.dueDate && <span className="hint">Blank = bill date + {vendor?.paymentTermsDays ?? 0} days</span>}</label>
          </fieldset>
          <div className="table-wrap">
            <table aria-label="Lines" className="lines">
              <thead><tr><th>Description</th><th>SAC</th><th className="num">Amount before GST</th><th className="num">GST %</th><th className="num">GST</th><th /></tr></thead>
              <tbody>
                {lines.map((l, i) => (
                  <tr key={i}>
                    <td><input aria-label={`Description ${i + 1}`} required minLength={2} maxLength={200} value={l.description}
                      onChange={(e) => setLine(i, { description: e.target.value })} /></td>
                    <td><input aria-label={`SAC ${i + 1}`} pattern="[0-9]{4,8}" title="4 to 8 digits" value={l.sacCode} onChange={(e) => setLine(i, { sacCode: e.target.value })} /></td>
                    <td className="num"><input aria-label={`Amount ${i + 1}`} type="number" required min={0.01} step="0.01" value={l.amount}
                      onChange={(e) => setLine(i, { amount: e.target.value })} /></td>
                    <td className="num"><input aria-label={`GST % ${i + 1}`} type="number" required min={0} max={100} step="0.01" value={l.taxRate}
                      onChange={(e) => setLine(i, { taxRate: e.target.value })} /></td>
                    <td className="num">{inr.format(lineTax(l))}</td>
                    <td>{lines.length > 1 && (
                      <button type="button" className="link danger" aria-label={`Remove line ${i + 1}`} onClick={() => setLines(lines.filter((_, j) => j !== i))}>Remove</button>
                    )}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <button type="button" className="link" disabled={lines.length >= 50} onClick={() => setLines([...lines, emptyLine])}>Add line</button>
          <fieldset disabled={busy} className="form-grid">
            <label className="span-all">Remarks<input maxLength={500} value={form.remarks} onChange={set('remarks')} /></label>
          </fieldset>
          <table className="totals" aria-label="Totals">
            <tbody>
              <tr><th>Before GST</th><td className="num">{inr.format(sub)}</td></tr>
              <tr><th>GST</th><td className="num">{inr.format(tax)}</td></tr>
              <tr><th>Round off</th><td className="num">{inr.format(r2(grand - sub - tax))}</td></tr>
              <tr className="grand"><th>Total</th><td className="num">{inr.format(grand)}</td></tr>
            </tbody>
          </table>
          <div className="actions">
            <button disabled={busy || !canRecord}>{busy ? 'Saving…' : 'Book bill'}</button>
            <span className="hint">A booked bill can’t be edited; cancel it and book it again.</span>
          </div>
        </form>
      )}
    </>
  );
}

function BillDetails({ id }: { id: string }) {
  const { can } = usePermissions();
  const [b, setB] = useState<ExpenseBill | null>(null);
  const { busy, error, setError, notice, act } = useDocAction();
  useEffect(() => {
    let alive = true;
    api.expenseBill(id).then((d) => alive && setB(d)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [id, setError]);
  if (!b) return error ? <p role="alert" className="error">{error}</p> : <p className="hint">Loading…</p>;
  const half = r2(b.taxTotal / 2);

  return (
    <>
      <p className="crumbs"><Link to={EXPENSE_BILL_ROUTE}>Expense bills</Link> › {b.number}</p>
      <div className="page-head">
        <h1>{b.number} {pill(b.status)}</h1>
        {b.status === 'Submitted' && can(PAGE, 'delete') && (
          <button className="link danger" disabled={busy} onClick={() => confirm(`Cancel ${b.number}?`) && act('Cancelled.', () => api.cancelExpenseBill(id), setB)}>Cancel bill</button>
        )}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      {notice && <p role="status" className="ok">{notice}</p>}
      {b.status === 'Submitted' && <DocumentMoney kind="expense-bill" id={b.id} partyId={b.vendorId} />}
      <section className="card">
        <dl className="facts" aria-label="Details">
          <dt>Vendor</dt><dd>{b.vendorName}{b.vendorTaxId && <span className="hint"> GSTIN {b.vendorTaxId}</span>}</dd>
          <dt>Expense</dt><dd>{b.head}</dd>
          <dt>Vendor bill</dt><dd>{b.vendorBillNo} · {fmtDate(b.vendorBillDate)}</dd>
          <dt>Booked on</dt><dd>{fmtDate(b.billDate)}{b.createdBy && ` by ${b.createdBy}`}</dd>
          <dt>Due</dt><dd>{fmtDate(b.dueDate)}</dd>
          {b.remarks && <><dt>Remarks</dt><dd>{b.remarks}</dd></>}
        </dl>
        <div className="table-wrap">
          <table aria-label="Lines">
            <thead><tr><th>Description</th><th>SAC</th><th className="num">Amount</th><th className="num">GST %</th><th className="num">GST</th></tr></thead>
            <tbody>
              {b.lines.map((l) => (
                <tr key={l.lineNo}>
                  <td>{l.description}</td><td>{l.sacCode ?? '—'}</td><td className="num">{inr.format(l.amount)}</td>
                  <td className="num">{l.taxRate}</td><td className="num">{inr.format(l.taxAmount)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
        <table className="totals" aria-label="Totals">
          <tbody>
            <tr><th>Before GST</th><td className="num">{inr.format(b.subTotal)}</td></tr>
            {b.isInterState ? <tr><th>IGST</th><td className="num">{inr.format(b.taxTotal)}</td></tr> : (
              <>
                <tr><th>CGST</th><td className="num">{inr.format(half)}</td></tr>
                <tr><th>SGST</th><td className="num">{inr.format(r2(b.taxTotal - half))}</td></tr>
              </>
            )}
            <tr><th>Round off</th><td className="num">{inr.format(b.roundOff)}</td></tr>
            <tr className="grand"><th>Total</th><td className="num">{inr.format(b.grandTotal)}</td></tr>
          </tbody>
        </table>
        <p className="hint">{b.amountInWords}</p>
      </section>
    </>
  );
}
