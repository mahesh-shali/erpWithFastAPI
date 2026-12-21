import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import { api, type Money, type MoneyKind, type MoneySummary, type OpenItem, type PagedResult } from '../../api/client';
import { usePermissions } from '../../auth/PermissionsContext';
import { errorText, fmtDate, inr, today } from '../inventory/format';
import { DocPill, Pager, useDocAction } from '../sales/shared';
import { ACCOUNTS_ROUTE, DOCUMENTS, EXPENSE_BILL_ROUTE, EXPENSE_HEADS, INCOME_HEADS, MODES, MONEY_ROUTE, PlanNeeded, n, r2, useAccounts } from './shared';

/** Receipts and payments are the same screen looked at from the two sides. */
const TEXT = {
  receipts: {
    title: 'Receipts', one: 'receipt', party: 'Customer', from: 'From', open: 'Invoices to collect', none: 'No invoice is waiting for money.', act: 'Receive',
    kindParty: 'From a customer', kindOther: 'Other income', head: 'Income', otherParty: 'Received from', heads: INCOME_HEADS, documents: 'invoices',
  },
  payments: {
    title: 'Payments', one: 'payment', party: 'Vendor', from: 'To', open: 'Bills to pay', none: 'No bill is waiting to be paid.', act: 'Pay',
    kindParty: 'To a vendor', kindOther: 'Direct expense', head: 'Expense', otherParty: 'Paid to', heads: EXPENSE_HEADS, documents: 'bills',
  },
};
const pill = (status: string) => <DocPill status={status} label={status === 'Submitted' ? 'Recorded' : status} />;

function DocumentLink({ kind, documentId, number }: { kind: OpenItem['kind']; documentId: string; number: string }) {
  const { can } = usePermissions();
  const d = DOCUMENTS[kind];
  return can(d.page, 'read') ? <Link to={`${d.route}/${documentId}`}>{number}</Link> : <>{number}</>;
}

// The key keeps one side's state from showing on the other when the menu switches between them.
export const ReceiptsPage = () => <MoneyListPage key="receipts" side="receipts" />;
export const PaymentsPage = () => <MoneyListPage key="payments" side="payments" />;
export const ReceiptPage = () => <MoneyPage key="receipts" side="receipts" />;
export const PaymentPage = () => <MoneyPage key="payments" side="payments" />;

/** Accounts › Receipts / Payments: what is still open, then what was recorded. */
function MoneyListPage({ side }: { side: MoneyKind }) {
  const t = TEXT[side];
  const { can } = usePermissions();
  const { accounts, canRecord, accountsError } = useAccounts();
  const [open, setOpen] = useState<OpenItem[] | null>(null);
  const [f, setF] = useState({ status: '', advances: false, search: '', page: 1 });
  const [search, setSearch] = useState('');
  const [data, setData] = useState<PagedResult<MoneySummary> | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    const timer = setTimeout(() => setF((x) => (x.search === search ? x : { ...x, search, page: 1 })), 300);
    return () => clearTimeout(timer);
  }, [search]);
  useEffect(() => {
    let alive = true;
    api.openItems(side).then((d) => alive && setOpen(d)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [side]);
  useEffect(() => {
    let alive = true;
    api.moneyList(side, f).then((d) => alive && setData(d)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [side, f]);

  const hasAccount = accounts.some((a) => a.isActive);
  const canAdd = canRecord === true && hasAccount && can(side, 'write');
  const now = today();
  const overdue = (i: OpenItem) => i.dueDate !== null && i.dueDate < now;
  const sum = (items: OpenItem[]) => inr.format(items.reduce((s, i) => s + i.outstanding, 0));
  const show = (v: string) => setF({ ...f, page: 1, advances: v === 'advances', status: v === 'advances' ? '' : v });

  return (
    <>
      <div className="page-head">
        <h1>{t.title}</h1>
        <div className="row-actions">
          {side === 'payments' && canRecord && can('expense-bills', 'write') && <Link to={`${EXPENSE_BILL_ROUTE}/new`}>New expense bill</Link>}
          {canAdd && <Link className="button" to={`${MONEY_ROUTE[side]}/new`}>New {t.one}</Link>}
        </div>
      </div>
      {(error ?? accountsError) && <p role="alert" className="error">{error ?? accountsError}</p>}
      {canRecord === false && <PlanNeeded />}
      {canRecord && !hasAccount && (
        <p className="card">First {can('bank-accounts', 'write') ? <Link to={ACCOUNTS_ROUTE}>add a bank account or cash box</Link> : 'ask an administrator to add a bank account'}:
          every {t.one} goes into or out of one.</p>
      )}

      <section className="card">
        <h2>{t.open}</h2>
        {open && open.length > 0 && (
          <p className="hint">{sum(open)} in all{open.some(overdue) && <>, <strong className="error">{sum(open.filter(overdue))} overdue</strong></>}</p>
        )}
        {open && open.length === 0 ? <p className="hint">{t.none}</p> : (
          <div className="table-wrap">
            <table aria-label={t.open}>
              <thead><tr><th>Number</th><th>{t.party}</th><th>Date</th><th>Due</th><th className="num">Total</th><th className="num">Open</th><th /></tr></thead>
              <tbody>
                {open?.map((i) => (
                  <tr key={i.documentId}>
                    <td><DocumentLink {...i} />{i.reference && <span className="hint"> · {i.reference}</span>}</td>
                    <td>{i.party}</td><td>{fmtDate(i.date)}</td>
                    <td>{i.dueDate ? fmtDate(i.dueDate) : '—'}{overdue(i) && <span className="tag danger">Overdue</span>}</td>
                    <td className="num">{inr.format(i.total)}</td><td className="num">{inr.format(i.outstanding)}</td>
                    <td className="row-actions">
                      {canAdd && <Link to={`${MONEY_ROUTE[side]}/new?partyId=${i.partyId}&documentId=${i.documentId}`} aria-label={`${t.act} ${i.number}`}>{t.act}</Link>}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>

      <section className="card">
        <h2>Recorded</h2>
        <div className="toolbar">
          <label>Show
            <select aria-label="Show" value={f.advances ? 'advances' : f.status} onChange={(e) => show(e.target.value)}>
              <option value="">All</option><option value="Submitted">Recorded</option><option value="advances">With an advance left</option>
              <option value="Cancelled">Cancelled</option>
            </select>
          </label>
          <label className="grow">Search<input type="search" placeholder={`Number, ${t.party.toLowerCase()}, reference or ${t.head.toLowerCase()}`} value={search}
            onChange={(e) => setSearch(e.target.value)} /></label>
        </div>
        <div className="table-wrap">
          <table aria-label={t.title}>
            <thead><tr><th>Number</th><th>Date</th><th>{t.from}</th><th>Account</th><th>Mode</th><th>Reference</th><th className="num">Amount</th><th>Status</th></tr></thead>
            <tbody>
              {data?.items.map((m) => (
                <tr key={m.id}>
                  <td><Link to={`${MONEY_ROUTE[side]}/${m.id}`}>{m.number}</Link></td><td>{fmtDate(m.date)}</td>
                  <td>{[m.head, m.party].filter(Boolean).join(' · ')}</td><td>{m.account}</td><td>{m.mode}</td><td>{m.reference ?? '—'}</td>
                  <td className="num">{inr.format(m.amount)}{m.unallocated > 0 && <div className="hint">{inr.format(m.unallocated)} advance</div>}</td>
                  <td>{pill(m.status)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
        {data && data.items.length === 0 && <p className="hint">Nothing found.</p>}
        {data && <Pager page={f.page} total={data.total} pageSize={data.pageSize} onPage={(page) => setF({ ...f, page })} />}
      </section>
    </>
  );
}

/** One open document with what this receipt / payment puts against it. */
interface Row extends Pick<OpenItem, 'kind' | 'documentId' | 'number' | 'reference' | 'date' | 'dueDate' | 'outstanding'> { amount: string; deduction: string }
const asRow = (i: OpenItem): Row => ({ ...i, amount: '', deduction: '' });
const allocated = (rows: Row[]) => r2(rows.reduce((s, r) => s + n(r.amount), 0));
const toRequest = (rows: Row[]) => rows.filter((r) => n(r.amount) + n(r.deduction) > 0)
  .map((r) => ({ kind: r.kind, documentId: r.documentId, amount: n(r.amount), deduction: n(r.deduction) }));

/** Puts the amount on the documents in the order shown (oldest due first), after their deductions. */
const spread = (rows: Row[], amount: number) => {
  let left = amount;
  return rows.map((r) => {
    const take = Math.max(0, Math.min(left, r2(r.outstanding - n(r.deduction))));
    left = r2(left - take);
    return { ...r, amount: take > 0 ? String(take) : '' };
  });
};

/** What is wrong with the rows, or null. The API checks again. */
const problem = (rows: Row[], amount: number) => {
  const over = rows.find((r) => r2(n(r.amount) + n(r.deduction)) > r.outstanding);
  if (over) return `Only ${inr.format(over.outstanding)} of ${over.number} is open.`;
  return allocated(rows) > amount ? `${inr.format(allocated(rows))} is set against documents, but the amount is only ${inr.format(amount)}.` : null;
};

function AllocationTable({ rows, onChange }: { rows: Row[]; onChange: (rows: Row[]) => void }) {
  const set = (i: number, patch: Partial<Row>) => onChange(rows.map((r, j) => (j === i ? { ...r, ...patch } : r)));
  return (
    <div className="table-wrap">
      <table aria-label="Set against" className="lines">
        <thead><tr><th>Document</th><th>Date</th><th>Due</th><th className="num">Open</th><th className="num">Amount</th><th className="num">TDS / deduction</th></tr></thead>
        <tbody>
          {rows.map((r, i) => (
            <tr key={r.documentId}>
              <td><DocumentLink {...r} />{r.reference && <span className="hint"> · {r.reference}</span>}</td>
              <td>{fmtDate(r.date)}</td><td>{r.dueDate ? fmtDate(r.dueDate) : '—'}</td><td className="num">{inr.format(r.outstanding)}</td>
              <td className="num"><input aria-label={`Amount ${r.number}`} type="number" min={0} step="0.01" value={r.amount}
                onChange={(e) => set(i, { amount: e.target.value })} /></td>
              <td className="num"><input aria-label={`Deduction ${r.number}`} type="number" min={0} step="0.01" value={r.deduction}
                onChange={(e) => set(i, { deduction: e.target.value })} /></td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

function MoneyPage({ side }: { side: MoneyKind }) {
  const { id } = useParams();
  return !id || id === 'new' ? <NewMoney side={side} /> : <MoneyDetails key={id} side={side} id={id} />;
}

/** …/new[?partyId=&documentId=]: with a document, its whole open amount is filled in. */
function NewMoney({ side }: { side: MoneyKind }) {
  const t = TEXT[side];
  const [params] = useSearchParams();
  const documentId = params.get('documentId');
  const navigate = useNavigate();
  const { accounts, canRecord, accountsError } = useAccounts();
  const [parties, setParties] = useState<{ id: string; name: string }[]>([]);
  const [other, setOther] = useState(false);
  const [form, setForm] = useState({
    accountId: '', partyId: params.get('partyId') ?? '', head: '', partyName: '', date: today(), mode: '', reference: '', remarks: '',
  });
  const [amount, setAmount] = useState('');
  const [typed, setTyped] = useState(false); // until an amount is typed, it follows what is set against the documents
  const [rows, setRows] = useState<Row[]>([]);
  const { busy, error, setError, act } = useDocAction();

  const usable = accounts.filter((a) => a.isActive);
  const accountId = form.accountId || usable[0]?.id || '';
  const mode = form.mode || (usable.find((a) => a.id === accountId)?.accountType === 'Cash' ? 'Cash' : 'NEFT');
  const set = (k: keyof typeof form) => (e: { target: { value: string } }) => setForm({ ...form, [k]: e.target.value });

  useEffect(() => {
    let alive = true;
    const lookup: Promise<{ id: string; name: string }[]> = side === 'receipts' ? api.lookupCustomers() : api.lookupVendors();
    lookup.then((p) => alive && setParties(p)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [side, setError]);
  useEffect(() => {
    if (!form.partyId || other) { setRows([]); return; }
    let alive = true;
    api.openItems(side, form.partyId).then((items) => {
      if (!alive) return;
      const next = items.map((i) => (i.documentId === documentId ? { ...asRow(i), amount: String(i.outstanding) } : asRow(i)));
      setRows(next);
      if (allocated(next) > 0) { setAmount(String(allocated(next))); setTyped(false); }
    }).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [side, form.partyId, other, documentId, setError]);

  const changeRows = (next: Row[]) => {
    setRows(next);
    if (!typed) setAmount(allocated(next) > 0 ? String(allocated(next)) : '');
  };
  const advance = r2(n(amount) - allocated(rows));

  async function save(e: FormEvent) {
    e.preventDefault();
    const wrong = other ? null : problem(rows, n(amount));
    if (wrong) { setError(wrong); return; }
    await act('Recorded.', () => api.recordMoney(side, {
      accountId, date: form.date, partyId: other ? null : form.partyId, head: other ? form.head.trim() : null,
      partyName: (other && form.partyName.trim()) || null, mode, reference: form.reference.trim() || null, amount: n(amount),
      remarks: form.remarks.trim() || null, allocations: other ? [] : toRequest(rows),
    }), (saved) => navigate(`${MONEY_ROUTE[side]}/${saved.id}`, { replace: true }));
  }

  const heading = <><p className="crumbs"><Link to={MONEY_ROUTE[side]}>{t.title}</Link> › New</p><h1>New {t.one}</h1></>;
  if (canRecord === false) return <>{heading}<PlanNeeded /></>;
  if (canRecord && usable.length === 0)
    return <>{heading}<p className="card">There is no active bank account or cash box yet. <Link to={ACCOUNTS_ROUTE}>Bank accounts</Link></p></>;

  return (
    <>
      {heading}
      {(error ?? accountsError) && <p role="alert" className="error">{error ?? accountsError}</p>}
      <form className="card" onSubmit={save} aria-label={`New ${t.one}`}>
        <fieldset disabled={busy} className="form-grid">
          <label>Kind
            <select aria-label="Kind" value={other ? 'other' : 'party'} onChange={(e) => setOther(e.target.value === 'other')}>
              <option value="party">{t.kindParty}</option><option value="other">{t.kindOther}</option>
            </select>
          </label>
          {other ? (
            <>
              <label>{t.head}<input required minLength={2} maxLength={100} list="money-heads" placeholder={`e.g. ${t.heads[0]}`} value={form.head} onChange={set('head')} /></label>
              <datalist id="money-heads">{t.heads.map((h) => <option key={h} value={h} />)}</datalist>
              <label>{t.otherParty}<input maxLength={200} placeholder="Optional" value={form.partyName} onChange={set('partyName')} /></label>
            </>
          ) : (
            <label>{t.party}
              <select aria-label={t.party} required value={form.partyId} onChange={set('partyId')}>
                <option value="">Choose…</option>{parties.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
              </select>
            </label>
          )}
          <label>Account
            <select aria-label="Account" required value={accountId} onChange={set('accountId')}>
              {usable.map((a) => <option key={a.id} value={a.id}>{a.name}</option>)}
            </select>
          </label>
          <label>Date<input type="date" required max={today()} value={form.date} onChange={set('date')} /></label>
          <label>Amount<input type="number" required min={0.01} step="0.01" value={amount}
            onChange={(e) => { setAmount(e.target.value); setTyped(e.target.value !== ''); }} /></label>
          <label>Mode
            <select aria-label="Mode" value={mode} onChange={set('mode')}>{MODES.map((m) => <option key={m}>{m}</option>)}</select>
          </label>
          <label>Reference<input maxLength={50} placeholder="UTR or cheque no." value={form.reference} onChange={set('reference')} /></label>
          <label className="span-all">Remarks<input maxLength={500} value={form.remarks} onChange={set('remarks')} /></label>
        </fieldset>
        {!other && form.partyId && (
          <>
            <div className="page-head">
              <h2>Set against {t.documents}</h2>
              {rows.length > 0 && (
                <button type="button" className="link" disabled={n(amount) <= 0} onClick={() => { setRows(spread(rows, n(amount))); setTyped(true); }}>Fill, oldest first</button>
              )}
            </div>
            {rows.length > 0 ? <AllocationTable rows={rows} onChange={changeRows} /> : <p className="hint">Nothing is open: the whole amount becomes an advance.</p>}
            {advance > 0 && <p>Advance: <strong>{inr.format(advance)}</strong> <span className="hint">Set it against later {t.documents} with “Adjust”.</span></p>}
          </>
        )}
        <div className="actions">
          <button disabled={busy || !accountId}>{busy ? 'Saving…' : `Record ${t.one}`}</button>
          <span className="hint">This records money that has already moved; it does not transfer any.</span>
        </div>
      </form>
    </>
  );
}

function MoneyDetails({ side, id }: { side: MoneyKind; id: string }) {
  const t = TEXT[side];
  const { can } = usePermissions();
  const { canRecord } = useAccounts();
  const [m, setM] = useState<Money | null>(null);
  const [rows, setRows] = useState<Row[] | null>(null); // not null = adjusting
  const { busy, error, setError, notice, act } = useDocAction();
  useEffect(() => {
    let alive = true;
    api.money(side, id).then((d) => alive && setM(d)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [side, id, setError]);

  /** Its own documents first (what it settled counts as open again), then the party's other open ones. */
  const startAdjusting = useCallback(async () => {
    const open = await api.openItems(side, m!.partyId!);
    const own = m!.allocations.map((a): Row => {
      const o = open.find((x) => x.documentId === a.documentId);
      return {
        kind: a.kind, documentId: a.documentId, number: a.number, reference: o?.reference ?? null, date: a.date, dueDate: o?.dueDate ?? null,
        outstanding: r2((o?.outstanding ?? 0) + a.amount + a.deduction), amount: String(a.amount || ''), deduction: String(a.deduction || ''),
      };
    });
    return [...own, ...open.filter((o) => !own.some((r) => r.documentId === o.documentId)).map(asRow)];
  }, [side, m]);

  if (!m) return error ? <p role="alert" className="error">{error}</p> : <p className="hint">Loading…</p>;
  const live = m.status === 'Submitted';
  const left = rows ? r2(m.amount - allocated(rows)) : m.unallocated;

  async function save(e: FormEvent) {
    e.preventDefault();
    const wrong = problem(rows!, m!.amount);
    if (wrong) { setError(wrong); return; }
    await act('Adjusted.', () => api.allocateMoney(side, id, toRequest(rows!)), (saved) => { setM(saved); setRows(null); });
  }

  return (
    <>
      <p className="crumbs"><Link to={MONEY_ROUTE[side]}>{t.title}</Link> › {m.number}</p>
      <div className="page-head">
        <h1>{m.number} {pill(m.status)}</h1>
        {live && !rows && (
          <div className="row-actions">
            {m.partyId && canRecord && can(side, 'update') && <button disabled={busy} onClick={() => act('', startAdjusting, setRows)}>Adjust</button>}
            {can(side, 'delete') && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Cancel ${m.number}? What it settled is open again.`)
                && act('Cancelled.', () => api.cancelMoney(side, id), setM)}>Cancel {t.one}</button>
            )}
          </div>
        )}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      {notice && <p role="status" className="ok">{notice}</p>}
      <section className="card">
        <dl className="facts" aria-label="Details">
          <dt>{t.from}</dt><dd>{[m.head, m.party].filter(Boolean).join(' · ')}</dd>
          <dt>Amount</dt><dd><strong>{inr.format(m.amount)}</strong> <span className="hint">{m.amountInWords}</span></dd>
          <dt>Date</dt><dd>{fmtDate(m.date)}</dd>
          <dt>Account</dt><dd>{m.account}</dd>
          <dt>Mode</dt><dd>{m.mode}{m.reference && ` · ${m.reference}`}</dd>
          {m.remarks && <><dt>Remarks</dt><dd>{m.remarks}</dd></>}
          {live && <><dt>Bank statement</dt><dd>{m.clearedOn ? `Seen on ${fmtDate(m.clearedOn)}` : 'Not ticked off yet'}</dd></>}
          {m.createdBy && <><dt>Recorded by</dt><dd>{m.createdBy}</dd></>}
        </dl>
      </section>
      {m.partyId && (
        <form className="card" onSubmit={save} aria-label="Set against documents">
          <h2>Set against {t.documents}</h2>
          {rows ? <AllocationTable rows={rows} onChange={setRows} /> : m.allocations.length > 0 && (
            <div className="table-wrap">
              <table aria-label="Set against">
                <thead><tr><th>Document</th><th>Date</th><th className="num">Total</th><th className="num">Amount</th><th className="num">TDS / deduction</th></tr></thead>
                <tbody>
                  {m.allocations.map((a) => (
                    <tr key={a.documentId}>
                      <td><DocumentLink {...a} /></td><td>{fmtDate(a.date)}</td><td className="num">{inr.format(a.total)}</td>
                      <td className="num">{inr.format(a.amount)}</td><td className="num">{a.deduction > 0 ? inr.format(a.deduction) : '—'}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
          {live && left > 0 && <p>Advance: <strong>{inr.format(left)}</strong></p>}
          {!live && <p className="hint">Cancelled: none of this counts any more.</p>}
          {rows && (
            <div className="actions">
              <button disabled={busy}>{busy ? 'Saving…' : 'Save'}</button>
              <button type="button" className="link" onClick={() => { setRows(null); setError(null); }}>Keep as it was</button>
            </div>
          )}
        </form>
      )}
    </>
  );
}
