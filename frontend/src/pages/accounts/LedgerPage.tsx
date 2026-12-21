import { useEffect, useState, type ReactNode } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { api, type LedgerStatement, type TrialBalance, type TrialBalanceRow } from '../../api/client';
import { usePermissions } from '../../auth/PermissionsContext';
import { saveFile } from '../../components/download';
import { errorText, fmtDate, inr } from '../inventory/format';
import { csvFile, PeriodFields, usePeriod } from './period';

/** Debit positive: "₹100.00 Dr". */
const drCr = (v: number) => (v === 0 ? inr.format(0) : `${inr.format(Math.abs(v))} ${v > 0 ? 'Dr' : 'Cr'}`);
const amount = (v: number) => (v === 0 ? '' : inr.format(v));

/** Accounts › General Ledger: the trial balance, and with ?ledger= one account's entries. The dates stay in the address, so Back returns to them. */
export function LedgerPage() {
  const [params] = useSearchParams();
  const ledger = params.get('ledger');
  const period = usePeriod();
  const { from, to, ready } = period;
  const [find, setFind] = useState('');
  const [balance, setBalance] = useState<TrialBalance | null>(null);
  const [statement, setStatement] = useState<LedgerStatement | null>(null);
  const [error, setError] = useState<string | null>(null);

  const link = (key?: string) => `?${new URLSearchParams({ ...(key && { ledger: key }), from, to })}`;

  useEffect(() => {
    if (!ready) return;
    let alive = true;
    setError(null);
    const failed = (e: unknown) => { if (alive) { setBalance(null); setStatement(null); setError(errorText(e)); } };
    if (ledger) api.ledgerStatement(ledger, from, to).then((d) => { if (alive) setStatement(d); }).catch(failed);
    else api.trialBalance(from, to).then((d) => { if (alive) setBalance(d); }).catch(failed);
    return () => { alive = false; };
  }, [ledger, from, to, ready]);

  const shown = ledger ? (statement?.key === ledger ? statement : null) : balance;
  const title = ledger ? statement?.key === ledger ? statement.name : 'Ledger' : 'General ledger';

  return (
    <>
      {ledger && <p className="crumbs"><Link to={link()}>General ledger</Link> › {title}</p>}
      <div className="page-head">
        <h1>{title}</h1>
        {shown && <button type="button" onClick={() => saveFile(ledger ? statementCsv(statement!) : balanceCsv(balance!))}>Download CSV</button>}
      </div>
      <div className="card toolbar">
        <PeriodFields {...period} />
        {!ledger && <label className="grow">Find<input type="search" aria-label="Find a ledger" placeholder="Customer, vendor, account or group" value={find} onChange={(e) => setFind(e.target.value)} /></label>}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      {ready && !shown && !error && <p className="hint">Loading…</p>}
      {!ledger && balance && <Balance data={balance} find={find} link={link} />}
      {ledger && shown && <Statement data={statement!} />}
    </>
  );
}

const HEAD = <><th className="num">Opening</th><th className="num">Debit</th><th className="num">Credit</th><th className="num">Closing</th></>;

function Balance({ data, find, link }: { data: TrialBalance; find: string; link: (key: string) => string }) {
  const text = find.trim().toLowerCase();
  const rows = data.rows.filter((r) => `${r.name} ${r.group}`.toLowerCase().includes(text));
  const groups = [...new Set(rows.map((r) => r.group))];
  const sum = (of: TrialBalanceRow[], k: 'opening' | 'debit' | 'credit' | 'closing') => Math.round(of.reduce((a, r) => a + r[k], 0) * 100) / 100;
  if (data.rows.length === 0) return <p className="card">Nothing is booked yet. Issued invoices, booked bills, receipts and payments appear here by themselves.</p>;
  return (
    <section className="card">
      <h2>Trial balance</h2>
      <p className="hint">Worked out from the issued documents; drafts and cancelled ones don’t count. Dr = owed to you, owned or spent; Cr = owed by you or earned.
        The value of the stock is not booked here: purchases count when they are billed. Profit &amp; Loss and the Balance Sheet add it.</p>
      {data.rows.some((r) => r.key === 'opening-difference' && r.closing !== 0) && (
        <p className="hint">“Difference in opening balances” is the other side of your bank accounts’ opening balances. Clear it with a
          journal voucher that says where the money came from, e.g. the owner’s capital.</p>
      )}
      <div className="table-wrap">
        <table aria-label="Trial balance">
          <thead><tr><th>Ledger</th>{HEAD}</tr></thead>
          {groups.map((g) => {
            const inGroup = rows.filter((r) => r.group === g);
            return (
              <tbody key={g} aria-label={g}>
                <tr className="group-row">
                  <th scope="rowgroup">{g}</th><th className="num">{drCr(sum(inGroup, 'opening'))}</th><th className="num">{amount(sum(inGroup, 'debit'))}</th>
                  <th className="num">{amount(sum(inGroup, 'credit'))}</th><th className="num">{drCr(sum(inGroup, 'closing'))}</th>
                </tr>
                {inGroup.map((r) => (
                  <tr key={r.key}>
                    <td><Link to={link(r.key)}>{r.name}</Link></td><td className="num">{drCr(r.opening)}</td><td className="num">{amount(r.debit)}</td>
                    <td className="num">{amount(r.credit)}</td><td className="num">{drCr(r.closing)}</td>
                  </tr>
                ))}
              </tbody>
            );
          })}
          {text === '' && (
            <tfoot>
              <tr><td><strong>Total Dr</strong></td><Strong>{inr.format(data.openingDebit)}</Strong><Strong>{inr.format(data.debit)}</Strong><td /><Strong>{inr.format(data.closingDebit)}</Strong></tr>
              <tr><td><strong>Total Cr</strong></td><Strong>{inr.format(data.openingCredit)}</Strong><td /><Strong>{inr.format(data.credit)}</Strong><Strong>{inr.format(data.closingCredit)}</Strong></tr>
            </tfoot>
          )}
        </table>
      </div>
      {rows.length === 0 && <p className="hint">No ledger matches “{find.trim()}”.</p>}
    </section>
  );
}

const Strong = ({ children }: { children: ReactNode }) => <td className="num"><strong>{children}</strong></td>;

function Statement({ data }: { data: LedgerStatement }) {
  const { pages, can } = usePermissions();
  /** The document's screen, if the user may open it. */
  const canOpen = (route: string) => pages.some((p) => (route === p.route || route.startsWith(`${p.route}/`)) && can(p.pageKey, 'read'));
  return (
    <section className="card">
      <p className="hint">{data.group}{data.key === 'profit-and-loss' && ' · income less expenses of the earlier financial years'}</p>
      <div className="table-wrap">
        <table aria-label="Entries">
          <thead><tr><th>Date</th><th>Type</th><th>Number</th><th>Against</th><th>Reference</th><th className="num">Debit</th><th className="num">Credit</th><th className="num">Balance</th></tr></thead>
          <tbody>
            <tr><td>{fmtDate(data.from)}</td><td colSpan={6}><strong>Opening balance</strong></td><td className="num">{drCr(data.opening)}</td></tr>
            {data.rows.map((r) => (
              <tr key={r.id}>
                <td>{fmtDate(r.date)}</td><td>{r.type}</td><td>{r.number && canOpen(r.route) ? <Link to={r.route}>{r.number}</Link> : r.number}</td><td>{r.against}</td>
                <td>{r.reference}</td><td className="num">{amount(r.debit)}</td><td className="num">{amount(r.credit)}</td><td className="num">{drCr(r.balance)}</td>
              </tr>
            ))}
            <tr><td>{fmtDate(data.to)}</td><td colSpan={4}><strong>Closing balance</strong></td><Strong>{inr.format(data.debit)}</Strong><Strong>{inr.format(data.credit)}</Strong>
              <Strong>{drCr(data.closing)}</Strong></tr>
          </tbody>
        </table>
      </div>
      {data.rows.length === 0 && <p className="hint">No entries in these dates.</p>}
    </section>
  );
}

const side = (v: number) => (v === 0 ? '' : v > 0 ? 'Dr' : 'Cr');

const balanceCsv = (d: TrialBalance) => csvFile('Trial_balance', `${d.from}_${d.to}`, [
  ['Group', 'Ledger', 'Opening', 'Dr/Cr', 'Debit', 'Credit', 'Closing', 'Dr/Cr'],
  ...d.rows.map((r) => [r.group, r.name, Math.abs(r.opening), side(r.opening), r.debit, r.credit, Math.abs(r.closing), side(r.closing)]),
]);

const statementCsv = (d: LedgerStatement) => csvFile(`Ledger_${d.name}`, `${d.from}_${d.to}`, [
  ['Date', 'Type', 'Number', 'Against', 'Reference', 'Debit', 'Credit', 'Balance', 'Dr/Cr'],
  [d.from, 'Opening balance', null, null, null, null, null, Math.abs(d.opening), side(d.opening)],
  ...d.rows.map((r) => [r.date, r.type, r.number, r.against, r.reference, r.debit, r.credit, Math.abs(r.balance), side(r.balance)]),
  [d.to, 'Closing balance', null, null, null, d.debit, d.credit, Math.abs(d.closing), side(d.closing)],
]);
