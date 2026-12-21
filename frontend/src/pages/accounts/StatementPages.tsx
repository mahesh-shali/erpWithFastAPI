import { useEffect, useState, type ReactNode } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { api, type BalanceSheet, type ProfitAndLoss, type StatementGroup } from '../../api/client';
import { usePermissions } from '../../auth/PermissionsContext';
import { saveFile } from '../../components/download';
import { errorText, fmtDate, inr, today } from '../inventory/format';
import { csvFile, PeriodFields, startYear, usePeriod, yearRange, YearSelect } from './period';

/** Loads whenever `key` changes; null = not yet. An answer that comes after the next question is dropped. */
function useStatement<T>(key: string, load: (() => Promise<T>) | null): { data?: T; error?: string } {
  const [state, setState] = useState<{ key: string; data?: T; error?: string } | null>(null);
  useEffect(() => {
    if (!load) return;
    let alive = true;
    load().then((data) => { if (alive) setState({ key, data }); }).catch((e) => { if (alive) setState({ key, error: errorText(e) }); });
    return () => { alive = false; };
    // eslint-disable-next-line react-hooks/exhaustive-deps -- key says what load() asks for
  }, [key]);
  return state?.key === key ? state : {};
}

/** Groups with their ledgers. Amounts in brackets are the other way round, as accountants write them. */
const money = (v: number) => (v < 0 ? `(${inr.format(-v)})` : inr.format(v));

function Groups({ groups, details, from, to }: { groups: StatementGroup[]; details: boolean; from: string; to: string }) {
  const { can } = usePermissions();
  const dates = new URLSearchParams({ from, to });
  const name = (key: string | null, text: string) => {
    if (key === 'profit-this-year') return can('profit-and-loss') ? <Link to={`/accounts/profit-and-loss?${dates}`}>{text}</Link> : text;
    return key && can('ledger') ? <Link to={`/accounts/ledger?${new URLSearchParams({ ledger: key, from, to })}`}>{text}</Link> : text;
  };
  return (
    <>
      {groups.map((g) => (
        <tbody key={g.name} aria-label={g.name}>
          <tr className="group-row"><th scope="rowgroup">{g.name}</th><th className="num">{money(g.amount)}</th></tr>
          {details && !(g.lines.length === 1 && g.lines[0].name === g.name) && g.lines.map((l) => (
            <tr key={l.key ?? l.name}><td>{name(l.key, l.name)}</td><td className="num">{money(l.amount)}</td></tr>
          ))}
        </tbody>
      ))}
    </>
  );
}

const Total = ({ name, amount }: { name: string; amount: number }) => (
  <tbody><tr><td><strong>{name}</strong></td><td className="num"><strong>{money(amount)}</strong></td></tr></tbody>
);

function Notes({ notes, children }: { notes: string[]; children: ReactNode }) {
  return <div className="card"><h2>About these figures</h2><p className="hint">{children}</p>{notes.map((n) => <p key={n} className="hint">{n}</p>)}</div>;
}

const Details = ({ on, set }: { on: boolean; set: (v: boolean) => void }) => (
  <label className="check-label"><input type="checkbox" checked={on} onChange={(e) => set(e.target.checked)} /> Show every account</label>
);

const csvRows = (part: string, groups: StatementGroup[]) => groups.flatMap((g) => g.lines.map((l) => [part, g.name, l.name, l.amount]));
const result = (what: string, v: number) => (v < 0 ? `${what} loss` : `${what} profit`);

/** Accounts › Profit & Loss: what was earned in a period of one financial year. */
export function ProfitAndLossPage() {
  const period = usePeriod();
  const { from, to, ready } = period;
  const [details, setDetails] = useState(true);
  const { data, error } = useStatement<ProfitAndLoss>(`${from} ${to}`, ready ? () => api.profitAndLoss(from, to) : null);
  const empty = data && [data.income, data.costs, data.otherIncome, data.expenses].every((g) => g.length === 0);
  return (
    <>
      <div className="page-head">
        <h1>Profit &amp; loss</h1>
        {data && !empty && <button type="button" onClick={() => saveFile(profitCsv(data))}>Download CSV</button>}
      </div>
      <div className="card toolbar"><PeriodFields {...period} /><Details on={details} set={setDetails} /></div>
      {error && <p role="alert" className="error">{error}</p>}
      {ready && !data && !error && <p className="hint">Loading…</p>}
      {empty && <p className="card">Nothing was earned or spent in these dates. Issued invoices, booked bills, receipts and payments appear here by themselves.</p>}
      {data && !empty && (
        <>
          <section className="card">
            <h2>{fmtDate(data.from)} to {fmtDate(data.to)}</h2>
            <div className="table-wrap">
              <table aria-label="Profit and loss">
                <thead><tr><th>Income</th><th className="num">Amount</th></tr></thead>
                <Groups groups={data.income} details={details} from={from} to={to} />
                <Total name="Total income" amount={sum(data.income)} />
                <thead><tr><th>Cost of what was sold</th><th className="num">Amount</th></tr></thead>
                <Groups groups={data.costs} details={details} from={from} to={to} />
                <Total name="Total cost" amount={sum(data.costs)} />
                <Total name={result('Gross', data.grossProfit)} amount={data.grossProfit} />
                <thead><tr><th>Other income and expenses</th><th className="num">Amount</th></tr></thead>
                <Groups groups={data.otherIncome} details={details} from={from} to={to} />
                <Groups groups={data.expenses} details={details} from={from} to={to} />
                <Total name={result('Net', data.netProfit)} amount={data.netProfit} />
              </table>
            </div>
          </section>
          <Notes notes={data.notes}>Worked out from the issued documents and the stock ledger; drafts and cancelled ones don’t count. Amounts are without GST.
            Stock is valued at its average cost. Depreciation and income tax count once you book them with a journal voucher.</Notes>
        </>
      )}
    </>
  );
}

/** Accounts › Balance Sheet: what the business owns and owes at the end of a day. */
export function BalanceSheetPage() {
  const [params, setParams] = useSearchParams();
  const [typing, setTyping] = useState<string | null>(null);   // a cleared date waits here until it is complete
  const date = typing ?? params.get('date') ?? today();
  const [details, setDetails] = useState(true);
  const change = (d: string) => { setTyping(d === '' ? d : null); if (d !== '') setParams({ date: d }, { replace: true }); };
  const { data, error } = useStatement<BalanceSheet>(date, date !== '' ? () => api.balanceSheet(date) : null);
  const empty = data && data.assets.length === 0 && data.liabilities.length === 0;
  const from = date && yearRange(startYear(date)).from;
  return (
    <>
      <div className="page-head">
        <h1>Balance sheet</h1>
        {data && !empty && <button type="button" onClick={() => saveFile(sheetCsv(data))}>Download CSV</button>}
      </div>
      <div className="card toolbar">
        <YearSelect year={startYear(date || today())} onChange={(y) => change(yearRange(y).to)} />
        <label>On<input type="date" value={date} onChange={(e) => change(e.target.value)} /></label>
        <Details on={details} set={setDetails} />
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      {date !== '' && !data && !error && <p className="hint">Loading…</p>}
      {empty && <p className="card">Nothing is booked up to this day.</p>}
      {data && !empty && (
        <>
          <div className="statement-sides">
            {([['Liabilities', data.liabilities, data.totalLiabilities], ['Assets', data.assets, data.totalAssets]] as const).map(([name, groups, total]) => (
              <section key={name} className="card">
                <h2>{name}</h2>
                <div className="table-wrap">
                  <table aria-label={name}>
                    <thead><tr><th>Account</th><th className="num">Amount</th></tr></thead>
                    <Groups groups={groups} details={details} from={from} to={date} />
                    <Total name={`Total ${name.toLowerCase()}`} amount={total} />
                  </table>
                </div>
              </section>
            ))}
          </div>
          <Notes notes={data.notes}>At the end of {fmtDate(data.date)}, worked out from the issued documents and the stock ledger. Stock is valued at its average cost.
            The profit stays here until the owner’s drawings or a dividend are booked.</Notes>
        </>
      )}
    </>
  );
}

const sum = (groups: StatementGroup[]) => Math.round(groups.reduce((a, g) => a + g.amount, 0) * 100) / 100;

const profitCsv = (d: ProfitAndLoss) => csvFile('Profit_and_loss', `${d.from}_${d.to}`, [
  ['Part', 'Group', 'Account', 'Amount'],
  ...csvRows('Income', d.income), ...csvRows('Cost of what was sold', d.costs), [result('Gross', d.grossProfit), null, null, d.grossProfit],
  ...csvRows('Other income', d.otherIncome), ...csvRows('Expenses', d.expenses), [result('Net', d.netProfit), null, null, d.netProfit],
]);

const sheetCsv = (d: BalanceSheet) => csvFile('Balance_sheet', d.date, [
  ['Side', 'Group', 'Account', 'Amount'],
  ...csvRows('Liabilities', d.liabilities), ['Total liabilities', null, null, d.totalLiabilities],
  ...csvRows('Assets', d.assets), ['Total assets', null, null, d.totalAssets],
]);
