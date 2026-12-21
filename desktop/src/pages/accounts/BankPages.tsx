import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { api, type BankAccount, type BankAccounts, type BankStatement, type StatementRow, type Transfer } from '../../api/client';
import { usePermissions } from '../../auth/PermissionsContext';
import { errorText, fmtDate, inr, num, today } from '../inventory/format';
import { useDocAction } from '../sales/shared';
import { ACCOUNTS_ROUTE, MODES, MONEY_ROUTE, PlanNeeded, STATEMENT_ROUTE, n, useAccounts } from './shared';

const ACCOUNTS_PAGE = 'bank-accounts';
const PAGE = 'bank-transactions';

/** Accounts › Banking › Bank Accounts: where money is kept, with the balance in the books. */
export function BankAccountsPage() {
  const { can } = usePermissions();
  const [data, setData] = useState<BankAccounts | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [editing, setEditing] = useState<BankAccount | 'new' | null>(null);
  const load = useCallback(async () => {
    try { setData(await api.bankAccounts()); setError(null); } catch (e) { setError(errorText(e)); }
  }, []);
  useEffect(() => { void load(); }, [load]);

  async function remove(a: BankAccount) {
    if (!confirm(`Delete ${a.name}?`)) return;
    try { await api.deleteBankAccount(a.id); await load(); } catch (e) { setError(errorText(e)); }
  }

  return (
    <>
      <div className="page-head">
        <h1>Bank accounts</h1>
        {data?.canRecord && can(ACCOUNTS_PAGE, 'write') && editing === null && <button onClick={() => setEditing('new')}>Add account</button>}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      {data?.canRecord === false && <PlanNeeded />}
      {editing !== null && (
        <AccountForm key={editing === 'new' ? 'new' : editing.id} account={editing === 'new' ? null : editing}
          onDone={async (saved) => { setEditing(null); if (saved) await load(); }} />
      )}
      <div className="card table-wrap">
        <table aria-label="Bank accounts">
          <thead><tr><th>Name</th><th>Type</th><th>Bank</th><th>Account no.</th><th>IFSC</th><th className="num">Balance</th><th>Status</th><th /></tr></thead>
          <tbody>
            {data?.accounts.map((a) => (
              <tr key={a.id}>
                <td>{can(PAGE, 'read') ? <Link to={`${STATEMENT_ROUTE}?accountId=${a.id}`}>{a.name}</Link> : a.name}</td>
                <td>{a.accountType}</td><td>{a.bankName ?? '—'}</td><td>{a.accountNo ?? '—'}</td><td>{a.ifsc ?? '—'}</td>
                <td className="num">{inr.format(a.balance)}</td><td>{a.isActive ? 'Active' : <span className="badge">Inactive</span>}</td>
                <td className="row-actions">
                  {data.canRecord && can(ACCOUNTS_PAGE, 'update') && <button className="link" onClick={() => setEditing(a)}>Edit</button>}
                  {can(ACCOUNTS_PAGE, 'delete') && <button className="link danger" onClick={() => remove(a)}>Delete</button>}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
        {data && data.accounts.length === 0 && <p className="hint">No accounts yet. Add your bank account with the balance it has today, and a cash box if you keep one.</p>}
      </div>
    </>
  );
}

function AccountForm({ account, onDone }: { account: BankAccount | null; onDone: (saved: boolean) => Promise<void> }) {
  const [form, setForm] = useState({
    name: account?.name ?? '', accountType: account?.accountType ?? 'Bank', bankName: account?.bankName ?? '', accountNo: account?.accountNo ?? '',
    ifsc: account?.ifsc ?? '', openingBalance: String(account?.openingBalance ?? ''), openingDate: account?.openingDate ?? today(),
  });
  const [isActive, setIsActive] = useState(account?.isActive ?? true);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const set = (k: keyof typeof form) => (e: { target: { value: string } }) => setForm({ ...form, [k]: e.target.value });
  const bank = form.accountType === 'Bank';

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    try {
      await api.saveBankAccount({
        name: form.name.trim(), accountType: form.accountType as BankAccount['accountType'], bankName: (bank && form.bankName.trim()) || null,
        accountNo: (bank && form.accountNo.trim()) || null, ifsc: (bank && form.ifsc.trim().toUpperCase()) || null,
        openingBalance: n(form.openingBalance), openingDate: form.openingDate, isActive,
      }, account?.id);
      await onDone(true);
    } catch (err) { setError(errorText(err)); setBusy(false); }
  }

  return (
    <form className="card form-grid" onSubmit={submit} aria-label={account ? 'Edit account' : 'Add account'}>
      <h2>{account ? `Edit ${account.name}` : 'Add account'}</h2>
      <label>Name<input required minLength={2} maxLength={100} placeholder="HDFC Current" value={form.name} onChange={set('name')} /></label>
      <label>Type<select aria-label="Type" value={form.accountType} onChange={set('accountType')}><option>Bank</option><option>Cash</option></select></label>
      {bank && (
        <>
          <label>Bank<input maxLength={100} value={form.bankName} onChange={set('bankName')} /></label>
          <label>Account no.<input pattern="[0-9A-Za-z]{6,34}" title="6 to 34 letters or digits" value={form.accountNo} onChange={set('accountNo')} /></label>
          <label>IFSC<input pattern="[A-Za-z]{4}0[A-Za-z0-9]{6}" title="Like HDFC0001234" value={form.ifsc} onChange={set('ifsc')} /></label>
        </>
      )}
      <label>Opening balance<input type="number" required step="0.01" value={form.openingBalance} onChange={set('openingBalance')} />
        {bank && <span className="hint">Minus for an overdraft</span>}</label>
      <label>Opening date<input type="date" required max={today()} value={form.openingDate} onChange={set('openingDate')} />
        <span className="hint">Nothing can be recorded before it</span></label>
      <label className="check-label"><input type="checkbox" checked={isActive} onChange={(e) => setIsActive(e.target.checked)} /> Active</label>
      <div className="actions">
        <button disabled={busy}>{busy ? 'Saving…' : 'Save'}</button>
        <button type="button" className="link" onClick={() => onDone(false)}>Cancel</button>
        {error && <span role="alert" className="error">{error}</span>}
      </div>
    </form>
  );
}

const monthStart = () => `${today().slice(0, 8)}01`;

/** Accounts › Banking › Bank Transactions[?accountId=]: an account's statement, transfers, and ticking off against the bank's own. */
export function BankTransactionsPage() {
  const { can } = usePermissions();
  const { accounts, canRecord, accountsError } = useAccounts();
  const [params, setParams] = useSearchParams();
  const active = accounts.filter((a) => a.isActive);
  const accountId = (accounts.find((a) => a.id === params.get('accountId')) ?? active[0] ?? accounts[0])?.id ?? '';
  const [from, setFrom] = useState(monthStart);
  const [to, setTo] = useState(today);
  const [onlyOpen, setOnlyOpen] = useState(false);
  const [bankDate, setBankDate] = useState('');
  const [transferring, setTransferring] = useState(false);
  const [data, setData] = useState<BankStatement | null>(null);
  const { busy, error, setError, notice, act } = useDocAction();

  const statement = useCallback(() => api.bankStatement(accountId, from, to), [accountId, from, to]);
  useEffect(() => {
    if (!accountId || !from || !to) return;
    let alive = true;
    statement().then((d) => { if (alive) { setData(d); setError(null); } })
      .catch((e) => { if (alive) { setData(null); setError(errorText(e)); } });
    return () => { alive = false; };
  }, [accountId, from, to, statement, setError]);
  /** Does something, then shows the statement as it is afterwards. */
  const change = (label: string, work: () => Promise<unknown>) => act(label, async () => { await work(); return statement(); }, setData);

  const number = (r: StatementRow) => {
    const side = r.kind === 'Receipt' ? 'receipts' : 'payments';
    return r.kind !== 'Transfer' && can(side, 'read') ? <Link to={`${MONEY_ROUTE[side]}/${r.id}`}>{r.number}</Link> : r.number;
  };
  // A cash box has no bank statement to compare with.
  const isBank = accounts.find((a) => a.id === data?.accountId)?.accountType !== 'Cash';
  const openOnly = onlyOpen && isBank;
  const rows = data?.rows.filter((r) => !openOnly || !r.clearedOn) ?? [];

  return (
    <>
      <div className="page-head">
        <h1>Bank transactions</h1>
        {canRecord && active.length > 1 && can(PAGE, 'write') && !transferring && (
          <button onClick={() => setTransferring(true)}>Transfer between accounts</button>
        )}
      </div>
      {(error ?? accountsError) && <p role="alert" className="error">{error ?? accountsError}</p>}
      {notice && <p role="status" className="ok">{notice}</p>}
      {canRecord === false && <PlanNeeded />}
      {canRecord !== null && accounts.length === 0 && <p className="card">No bank account yet. <Link to={ACCOUNTS_ROUTE}>Bank accounts</Link></p>}
      {transferring && (
        <TransferForm from={accountId} accounts={active} busy={busy} onCancel={() => setTransferring(false)}
          onSave={(t) => void change('Transfer recorded.', async () => { await api.transferMoney(t); setTransferring(false); })} />
      )}
      {accounts.length > 0 && (
        <div className="card toolbar">
          <label>Account
            <select aria-label="Account" value={accountId} onChange={(e) => setParams({ accountId: e.target.value }, { replace: true })}>
              {accounts.map((a) => <option key={a.id} value={a.id}>{a.name}{!a.isActive && ' · inactive'}</option>)}
            </select>
          </label>
          <label>From<input type="date" max={to} value={from} onChange={(e) => setFrom(e.target.value)} /></label>
          <label>To<input type="date" min={from} value={to} onChange={(e) => setTo(e.target.value)} /></label>
          {isBank && <label className="check-label"><input type="checkbox" checked={onlyOpen} onChange={(e) => setOnlyOpen(e.target.checked)} /> Only not ticked off</label>}
        </div>
      )}
      {data && (
        <>
          <section className="stats" aria-label="Balances today">
            <div className="card stat"><span>Balance in the books</span><strong>{inr.format(data.bookBalance)}</strong></div>
            {isBank && <div className="card stat"><span>Should be at the bank</span><strong>{inr.format(data.bankBalance)}</strong></div>}
            {isBank && <div className="card stat"><span>Not ticked off</span><strong>{num.format(data.notCleared)}</strong></div>}
          </section>
          <section className="card">
            {isBank && can(PAGE, 'update') && (
              <div className="toolbar">
                <label>Bank date for ticks<input type="date" max={today()} value={bankDate} onChange={(e) => setBankDate(e.target.value)} /></label>
                <span className="hint grow">Tick what the bank’s own statement shows. Blank date = the transaction’s own date. “Should be at the bank” counts only ticked
                  transactions: when it equals the bank’s balance, nothing is missing.</span>
              </div>
            )}
            <div className="table-wrap">
              <table aria-label="Statement">
                <thead>
                  <tr><th>Date</th><th>Number</th><th>Details</th><th>Mode</th><th className="num">In</th><th className="num">Out</th><th className="num">Balance</th>
                    <th>{isBank && 'At the bank'}</th><th /></tr>
                </thead>
                <tbody>
                  {!openOnly && (
                    <tr><td>{fmtDate(data.from)}</td><td /><td colSpan={4}><strong>Opening balance</strong></td><td className="num">{inr.format(data.opening)}</td><td colSpan={2} /></tr>
                  )}
                  {rows.map((r) => (
                    <tr key={r.id}>
                      <td>{fmtDate(r.date)}</td><td>{number(r)}</td><td>{r.details}</td><td>{r.mode}{r.reference && <span className="hint"> · {r.reference}</span>}</td>
                      <td className="num">{r.moneyIn > 0 ? inr.format(r.moneyIn) : ''}</td><td className="num">{r.moneyOut > 0 ? inr.format(r.moneyOut) : ''}</td>
                      <td className="num">{inr.format(r.balance)}</td>
                      <td>{isBank && (
                        <label className="check-label">
                          <input type="checkbox" aria-label={`${r.number} is on the bank statement`} checked={r.clearedOn !== null} disabled={busy || !can(PAGE, 'update')}
                            onChange={() => change(r.clearedOn ? `${r.number}: tick taken off.` : `${r.number} ticked off.`,
                              () => api.clearTransaction(r.id, data.accountId, r.clearedOn ? null : bankDate || r.date))} />
                          {r.clearedOn && fmtDate(r.clearedOn)}
                        </label>
                      )}</td>
                      <td>
                        {r.kind === 'Transfer' && can(PAGE, 'delete') && (
                          <button className="link danger" disabled={busy} aria-label={`Cancel ${r.number}`}
                            onClick={() => confirm(`Cancel transfer ${r.number}?`) && change(`${r.number} cancelled.`, () => api.cancelTransfer(r.id))}>Cancel</button>
                        )}
                      </td>
                    </tr>
                  ))}
                  {!openOnly && (
                    <tr><td>{fmtDate(data.to)}</td><td /><td colSpan={2}><strong>Closing balance</strong></td><td className="num">{inr.format(data.moneyIn)}</td>
                      <td className="num">{inr.format(data.moneyOut)}</td><td className="num"><strong>{inr.format(data.closing)}</strong></td><td colSpan={2} /></tr>
                  )}
                </tbody>
              </table>
            </div>
            {rows.length === 0 && <p className="hint">{openOnly ? 'Everything in this period is ticked off.' : 'Nothing was recorded in this period.'}</p>}
          </section>
        </>
      )}
    </>
  );
}

function TransferForm({ from, accounts, busy, onSave, onCancel }: {
  from: string; accounts: { id: string; name: string }[]; busy: boolean; onSave: (t: Transfer) => void; onCancel: () => void;
}) {
  const [form, setForm] = useState({
    from: accounts.some((a) => a.id === from) ? from : accounts[0].id, to: '', date: today(), amount: '', mode: 'NEFT', reference: '', remarks: '',
  });
  const set = (k: keyof typeof form) => (e: { target: { value: string } }) => setForm({ ...form, [k]: e.target.value });
  const options = (except?: string) => accounts.filter((a) => a.id !== except).map((a) => <option key={a.id} value={a.id}>{a.name}</option>);

  function submit(e: FormEvent) {
    e.preventDefault();
    onSave({
      fromAccountId: form.from, toAccountId: form.to, date: form.date, amount: n(form.amount), mode: form.mode,
      reference: form.reference.trim() || null, remarks: form.remarks.trim() || null,
    });
  }

  return (
    <form className="card form-grid" aria-label="Transfer" onSubmit={submit}>
      <h2>Transfer between accounts</h2>
      <label>From account
        <select aria-label="From account" value={form.from} onChange={(e) => setForm({ ...form, from: e.target.value, to: e.target.value === form.to ? '' : form.to })}>{options()}</select>
      </label>
      <label>To account
        <select aria-label="To account" required value={form.to} onChange={set('to')}><option value="">Choose…</option>{options(form.from)}</select>
      </label>
      <label>Transfer date<input type="date" required max={today()} value={form.date} onChange={set('date')} /></label>
      <label>Amount<input type="number" required min={0.01} step="0.01" value={form.amount} onChange={set('amount')} /></label>
      <label>Mode<select aria-label="Mode" value={form.mode} onChange={set('mode')}>{MODES.map((m) => <option key={m}>{m}</option>)}</select></label>
      <label>Reference<input maxLength={50} value={form.reference} onChange={set('reference')} /></label>
      <label className="span-all">Remarks<input maxLength={500} placeholder="e.g. Cash drawn for the office" value={form.remarks} onChange={set('remarks')} /></label>
      <div className="actions">
        <button disabled={busy}>{busy ? 'Saving…' : 'Record transfer'}</button>
        <button type="button" className="link" onClick={onCancel}>Close</button>
      </div>
    </form>
  );
}
