import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import { api, type JournalLedger, type JournalLedgers, type JournalVoucher, type JournalVoucherSummary, type PagedResult } from '../../api/client';
import { usePermissions } from '../../auth/PermissionsContext';
import { errorText, fmtDate, inr, today } from '../inventory/format';
import { DocPill, Pager, useDocAction } from '../sales/shared';
import { n, r2 } from './shared';

const PAGE = 'journal-vouchers';
export const JOURNAL_ROUTE = '/accounts/journal-vouchers';
const pill = (status: string) => <DocPill status={status} label={status === 'Submitted' ? 'Booked' : status} />;

/** The ledgers a line can be on, and the groups a new one can belong to. */
function useLedgers() {
  const [data, setData] = useState<JournalLedgers | null>(null);
  const [ledgersError, setError] = useState<string | null>(null);
  const reload = useCallback(() => api.journalLedgers().then((d) => { setData(d); setError(null); }).catch((e) => setError(errorText(e))), []);
  useEffect(() => { void reload(); }, [reload]);
  return { ledgers: data?.ledgers ?? [], groups: data?.groups ?? [], ledgersError, reload };
}

/** Accounts › Vouchers › Journal Vouchers: entries no document makes (opening capital, depreciation, provisions, corrections). */
export function JournalVouchersPage() {
  const { can } = usePermissions();
  const [f, setF] = useState({ status: '', search: '', page: 1 });
  const [search, setSearch] = useState('');
  const [data, setData] = useState<PagedResult<JournalVoucherSummary> | null>(null);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => { const t = setTimeout(() => setF((x) => (x.search === search ? x : { ...x, search, page: 1 })), 300); return () => clearTimeout(t); }, [search]);
  useEffect(() => {
    let alive = true;
    api.journalVouchers(f).then((d) => alive && setData(d)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [f]);

  return (
    <>
      <div className="page-head">
        <h1>Journal vouchers</h1>
        {can(PAGE, 'write') && <Link className="button" to={`${JOURNAL_ROUTE}/new`}>New journal voucher</Link>}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      <div className="card toolbar">
        <label>Status
          <select aria-label="Status" value={f.status} onChange={(e) => setF({ ...f, status: e.target.value, page: 1 })}>
            <option value="">All</option><option value="Submitted">Booked</option><option>Cancelled</option>
          </select>
        </label>
        <label className="grow">Search<input type="search" placeholder="Number or narration" value={search} onChange={(e) => setSearch(e.target.value)} /></label>
      </div>
      <div className="card table-wrap">
        <table aria-label="Journal vouchers">
          <thead><tr><th>Number</th><th>Date</th><th>Narration</th><th className="num">Amount</th><th>Status</th></tr></thead>
          <tbody>
            {data?.items.map((v) => (
              <tr key={v.id}>
                <td><Link to={`${JOURNAL_ROUTE}/${v.id}`}>{v.number}</Link></td><td>{fmtDate(v.date)}</td><td>{v.narration}</td>
                <td className="num">{inr.format(v.total)}</td><td>{pill(v.status)}</td>
              </tr>
            ))}
          </tbody>
        </table>
        {data && data.items.length === 0 && <p className="hint">No journal vouchers found. Invoices, bills, receipts and payments are in the ledger by themselves; a voucher is for
          everything else, such as opening capital, depreciation or a correction.</p>}
        {data && <Pager page={f.page} total={data.total} pageSize={data.pageSize} onPage={(page) => setF({ ...f, page })} />}
      </div>
      <OwnLedgers />
    </>
  );
}

function OwnLedgers() {
  const { can } = usePermissions();
  const { ledgers, groups, ledgersError, reload } = useLedgers();
  const [editing, setEditing] = useState<JournalLedger | 'new' | null>(null);
  const { busy, error, notice, act } = useDocAction();
  const own = ledgers.filter((l) => l.ownId);
  return (
    <section className="card" aria-label="Your ledgers">
      <div className="toolbar">
        <h2 className="grow">Your ledgers</h2>
        {can(PAGE, 'write') && editing === null && <button type="button" className="link" onClick={() => setEditing('new')}>Add ledger</button>}
      </div>
      <p className="hint">Customers, vendors, sales, purchases and GST have their ledgers already. Add others here, such as Machinery or Depreciation. A payment, receipt or expense
        bill with the same name as its expense or income goes to your ledger too.</p>
      {(error ?? ledgersError) && <p role="alert" className="error">{error ?? ledgersError}</p>}
      {notice && <p role="status" className="ok">{notice}</p>}
      {editing !== null && (
        <LedgerForm key={editing === 'new' ? 'new' : editing.key} ledger={editing === 'new' ? null : editing} groups={groups} onClose={() => setEditing(null)}
          onSaved={() => { setEditing(null); void reload(); }} />
      )}
      {own.length > 0 && (
        <div className="table-wrap">
          <table aria-label="Your ledgers">
            <thead><tr><th>Ledger</th><th>Group</th><th /></tr></thead>
            <tbody>
              {own.map((l) => (
                <tr key={l.key}>
                  <td>{l.name}</td><td>{l.group}</td>
                  <td>
                    {can(PAGE, 'update') && <button type="button" className="link" aria-label={`Edit ${l.name}`} disabled={busy} onClick={() => setEditing(l)}>Edit</button>}{' '}
                    {can(PAGE, 'delete') && (
                      <button type="button" className="link danger" aria-label={`Delete ${l.name}`} disabled={busy}
                        onClick={() => confirm(`Delete the ledger ${l.name}?`) && act(`${l.name} deleted.`, () => api.deleteJournalLedger(l.ownId!), () => void reload())}>Delete</button>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}

function LedgerForm({ ledger, groups, onSaved, onClose }: {
  ledger: JournalLedger | null; groups: string[]; onSaved: (l: JournalLedger) => void; onClose: () => void;
}) {
  const [name, setName] = useState(ledger?.name ?? '');
  const [group, setGroup] = useState(ledger?.group ?? '');
  const { busy, error, act } = useDocAction();
  const save = (e: FormEvent) => {
    e.preventDefault();
    void act('Saved.', () => api.saveJournalLedger({ name: name.trim(), group }, ledger?.ownId ?? undefined), onSaved);
  };
  return (
    <form className="card form-grid" aria-label="Ledger" onSubmit={save}>
      <label>Ledger name<input autoFocus required minLength={2} maxLength={100} placeholder="e.g. Machinery" value={name} onChange={(e) => setName(e.target.value)} /></label>
      <label>Group
        <select aria-label="Group" required value={group} onChange={(e) => setGroup(e.target.value)}>
          <option value="">Choose…</option>{groups.map((g) => <option key={g}>{g}</option>)}
        </select>
      </label>
      {error && <p role="alert" className="error span-all">{error}</p>}
      <div className="actions">
        <button disabled={busy}>{busy ? 'Saving…' : 'Save ledger'}</button>
        <button type="button" className="link" onClick={onClose}>Close</button>
      </div>
    </form>
  );
}

export function JournalVoucherPage() {
  const { id } = useParams();
  const [params] = useSearchParams();
  return !id || id === 'new' ? <NewVoucher copy={params.get('copy')} /> : <VoucherDetails key={id} id={id} />;
}

interface Line { ledger: string; debit: string; credit: string }
const empty: Line = { ledger: '', debit: '', credit: '' };
const text = (v: number) => (v > 0 ? String(v) : '');

function NewVoucher({ copy }: { copy: string | null }) {
  const navigate = useNavigate();
  const { ledgers, groups, ledgersError, reload } = useLedgers();
  const [date, setDate] = useState(today());
  const [narration, setNarration] = useState('');
  const [lines, setLines] = useState<Line[]>([empty, empty]);
  const [adding, setAdding] = useState(false);
  const { busy, error, setError, act } = useDocAction();
  useEffect(() => {
    if (!copy) return;
    let alive = true;
    api.journalVoucher(copy).then((v) => {
      if (!alive) return;
      setNarration(v.narration);
      setLines(v.lines.map((l) => ({ ledger: l.name, debit: text(l.debit), credit: text(l.credit) })));
    }).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [copy, setError]);

  const setLine = (i: number, patch: Partial<Line>) => setLines(lines.map((l, j) => (j === i ? { ...l, ...patch } : l)));
  const sum = (k: 'debit' | 'credit') => r2(lines.reduce((s, l) => s + r2(n(l[k])), 0));
  const [debit, credit] = [sum('debit'), sum('credit')];
  const gap = r2(debit - credit);
  /** Names are unique, in any capitals. */
  const find = (name: string) => ledgers.find((l) => l.name.toLowerCase() === name.trim().toLowerCase());
  /** The next line takes what is missing. */
  const addLine = () => setLines([...lines, { ledger: '', debit: text(-gap), credit: text(gap) }]);

  async function save(e: FormEvent) {
    e.preventDefault();
    const unknown = lines.find((l) => !find(l.ledger));
    if (unknown) { setError(`There is no ledger called “${unknown.ledger.trim()}”. Choose one from the list, or add it with “New ledger”.`); return; }
    await act('Booked.', () => api.createJournalVoucher({
      date, narration: narration.trim(), lines: lines.map((l) => ({ ledger: find(l.ledger)!.key, debit: n(l.debit), credit: n(l.credit) })),
    }), (v) => navigate(`${JOURNAL_ROUTE}/${v.id}`, { replace: true }));
  }

  return (
    <>
      <p className="crumbs"><Link to={JOURNAL_ROUTE}>Journal vouchers</Link> › New</p>
      <div className="page-head">
        <h1>New journal voucher</h1>
        {!adding && <button type="button" onClick={() => setAdding(true)}>New ledger</button>}
      </div>
      {(error ?? ledgersError) && <p role="alert" className="error">{error ?? ledgersError}</p>}
      {adding && (
        <LedgerForm ledger={null} groups={groups} onClose={() => setAdding(false)} onSaved={(l) => {
          setAdding(false);
          const free = lines.findIndex((x) => x.ledger.trim() === '');
          if (free >= 0) setLine(free, { ledger: l.name });
          void reload();
        }} />
      )}
      <form className="card" aria-label="Journal voucher" onSubmit={save}>
        <fieldset disabled={busy} className="form-grid">
          <label>Date<input type="date" required max={today()} value={date} onChange={(e) => setDate(e.target.value)} /></label>
          <label className="span-all">Narration<input required minLength={3} maxLength={500} placeholder="What this entry is for" value={narration} onChange={(e) => setNarration(e.target.value)} /></label>
        </fieldset>
        <datalist id="journal-ledgers">{ledgers.map((l) => <option key={l.key} value={l.name}>{l.group}</option>)}</datalist>
        <div className="table-wrap">
          <table aria-label="Lines" className="lines">
            <thead><tr><th>Ledger</th><th className="num">Debit</th><th className="num">Credit</th><th /></tr></thead>
            <tbody>
              {lines.map((l, i) => (
                <tr key={i}>
                  <td><input aria-label={`Ledger ${i + 1}`} required list="journal-ledgers" placeholder="Type to search" value={l.ledger} onChange={(e) => setLine(i, { ledger: e.target.value })} />
                    {find(l.ledger) && <span className="hint">{find(l.ledger)!.group}</span>}</td>
                  <td className="num"><input aria-label={`Debit ${i + 1}`} type="number" min={0.01} step="0.01" required={l.credit === ''} value={l.debit}
                    onChange={(e) => setLine(i, { debit: e.target.value, credit: e.target.value === '' ? l.credit : '' })} /></td>
                  <td className="num"><input aria-label={`Credit ${i + 1}`} type="number" min={0.01} step="0.01" required={l.debit === ''} value={l.credit}
                    onChange={(e) => setLine(i, { credit: e.target.value, debit: e.target.value === '' ? l.debit : '' })} /></td>
                  <td>{lines.length > 2 && (
                    <button type="button" className="link danger" aria-label={`Remove line ${i + 1}`} onClick={() => setLines(lines.filter((_, j) => j !== i))}>Remove</button>
                  )}</td>
                </tr>
              ))}
            </tbody>
            <tfoot><tr><td>Total</td><td className="num">{inr.format(debit)}</td><td className="num">{inr.format(credit)}</td><td /></tr></tfoot>
          </table>
        </div>
        <button type="button" className="link" disabled={lines.length >= 50} onClick={addLine}>Add line</button>
        {gap !== 0 && <p className="hint" role="status">{inr.format(Math.abs(gap))} more on the {gap > 0 ? 'credit' : 'debit'} side and the two are equal.</p>}
        <div className="actions">
          <button disabled={busy || gap !== 0 || debit === 0}>{busy ? 'Saving…' : 'Book voucher'}</button>
          <span className="hint">A booked voucher can’t be edited; cancel it and book a copy. On a customer or vendor it changes the balance in the ledger, but settles no invoice or bill.</span>
        </div>
      </form>
    </>
  );
}

function VoucherDetails({ id }: { id: string }) {
  const { can } = usePermissions();
  const [v, setV] = useState<JournalVoucher | null>(null);
  const { busy, error, setError, notice, act } = useDocAction();
  useEffect(() => {
    let alive = true;
    api.journalVoucher(id).then((d) => alive && setV(d)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [id, setError]);
  if (!v) return error ? <p role="alert" className="error">{error}</p> : <p className="hint">Loading…</p>;

  return (
    <>
      <p className="crumbs"><Link to={JOURNAL_ROUTE}>Journal vouchers</Link> › {v.number}</p>
      <div className="page-head">
        <h1>{v.number} {pill(v.status)}</h1>
        <div className="row-actions">
          {v.status === 'Submitted' && can(PAGE, 'delete') && (
            <button className="link danger" disabled={busy} onClick={() => confirm(`Cancel ${v.number}?`) && act('Cancelled.', () => api.cancelJournalVoucher(id), setV)}>Cancel voucher</button>
          )}
          {can(PAGE, 'write') && <Link className="button" to={`${JOURNAL_ROUTE}/new?copy=${id}`}>Copy</Link>}
        </div>
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      {notice && <p role="status" className="ok">{notice}</p>}
      <section className="card">
        <dl className="facts" aria-label="Details">
          <dt>Date</dt><dd>{fmtDate(v.date)}</dd>
          <dt>Narration</dt><dd>{v.narration}</dd>
          {v.createdBy && <><dt>Booked by</dt><dd>{v.createdBy}</dd></>}
        </dl>
        <div className="table-wrap">
          <table aria-label="Lines">
            <thead><tr><th>Ledger</th><th>Group</th><th className="num">Debit</th><th className="num">Credit</th></tr></thead>
            <tbody>
              {v.lines.map((l) => (
                <tr key={l.lineNo}>
                  <td>{can('ledger') ? <Link to={`/accounts/ledger?ledger=${encodeURIComponent(l.ledger)}`}>{l.name}</Link> : l.name}</td><td>{l.group}</td>
                  <td className="num">{l.debit > 0 && inr.format(l.debit)}</td><td className="num">{l.credit > 0 && inr.format(l.credit)}</td>
                </tr>
              ))}
              <tr><td colSpan={2}><strong>Total</strong></td><td className="num"><strong>{inr.format(v.total)}</strong></td><td className="num"><strong>{inr.format(v.total)}</strong></td></tr>
            </tbody>
          </table>
        </div>
        <p className="hint">{v.amountInWords}</p>
      </section>
    </>
  );
}
