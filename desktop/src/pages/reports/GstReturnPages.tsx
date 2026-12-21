import { useEffect, useState, type ReactNode } from 'react';
import { Link } from 'react-router-dom';
import { ApiError, api, type ExportFile, type ExportProblem, type Gstr1, type TallyPreview } from '../../api/client';
import { useAuth } from '../../auth/AuthContext';
import { saveFile } from '../../components/download';
import { errorText, fmtDate, inr, num, today } from '../inventory/format';
import { BILLING_ROUTE } from '../sales/InvoiceGst';

const pad = (n: number) => String(n).padStart(2, '0');
/** "2026-12" moved by a number of months. */
const addMonths = (month: string, by: number) => {
  const [y, m] = month.split('-').map(Number);
  const d = new Date(y, m - 1 + by, 1);
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}`;
};
const lastDay = (month: string) => {
  const [y, m] = month.split('-').map(Number);
  return `${month}-${pad(new Date(y, m, 0).getDate())}`;
};
const monthName = (month: string) => new Date(`${month}-01T00:00:00`).toLocaleDateString('en-IN', { month: 'long', year: 'numeric' });
const thisMonth = () => today().slice(0, 7);

/** Loads a report again whenever `key` changes; a 402 means the plan doesn't include it. */
function useReport<T>(key: string | null, load: () => Promise<T>) {
  const [state, setState] = useState<{ data: T | null; error: string | null; locked: boolean }>({ data: null, error: null, locked: false });
  useEffect(() => {
    if (key === null) return;
    let alive = true;
    setState((s) => ({ ...s, data: null, error: null }));
    load().then((data) => alive && setState({ data, error: null, locked: false }))
      .catch((e) => alive && setState({ data: null, error: errorText(e), locked: e instanceof ApiError && e.status === 402 }));
    return () => { alive = false; };
    // eslint-disable-next-line react-hooks/exhaustive-deps -- key stands for everything load() uses
  }, [key]);
  return state;
}

function useDownload() {
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const download = async (get: () => Promise<ExportFile>) => {
    setBusy(true); setNotice(null); setError(null);
    try {
      const f = await get();
      saveFile(f);
      setNotice(`${f.fileName} downloaded.`);
    } catch (e) { setError(errorText(e)); } finally { setBusy(false); }
  };
  return { busy, notice, error, download, clear: () => { setNotice(null); setError(null); } };
}

function PlanNeeded({ what }: { what: string }) {
  const { user } = useAuth();
  const isAdmin = user?.role === 'SuperAdmin' || user?.role === 'Admin';
  return (
    <section className="card" aria-label="Plan needed">
      <h2>🔒 {what} needs a paid plan</h2>
      <p>It is part of Pro with the option “GSTR-1 and Tally upload”, and of Pro Max.</p>
      {isAdmin ? <Link className="button" to={BILLING_ROUTE}>See the plans</Link> : <p className="hint">Ask your administrator to upgrade.</p>}
    </section>
  );
}

function Problems({ problems }: { problems: ExportProblem[] }) {
  if (problems.length === 0) return null;
  const errors = problems.filter((p) => p.severity === 'Error').length;
  return (
    <section className="card" aria-label="Checks">
      <h2>{errors > 0 ? `${errors} to correct before the file can be made` : 'Worth a look'}</h2>
      <ul className="checks">
        {[...problems].sort((a, b) => Number(b.severity === 'Error') - Number(a.severity === 'Error')).map((p, i) => (
          <li key={i}>
            <span className={`tag ${p.severity === 'Error' ? 'danger' : 'warn'}`}>{p.severity}</span>{' '}
            {p.route ? <Link to={p.route}>{p.document ?? 'Settings › Company'}</Link> : p.document}{(p.route || p.document) && ': '}{p.message}
          </li>
        ))}
      </ul>
      {problems.some((p) => p.severity === 'Error' && p.document) && (
        <p className="hint">An issued document keeps the details it was issued with. Correct the item or customer, then cancel the document and issue it again.</p>
      )}
    </section>
  );
}

const Money = ({ v }: { v: number }) => <td className="num">{inr.format(v)}</td>;
const Table = ({ label, head, children }: { label: string; head: ReactNode; children: ReactNode }) => (
  <div className="table-wrap"><table aria-label={label}><thead><tr>{head}</tr></thead><tbody>{children}</tbody></table></div>
);
const TAX_HEAD = <><th className="num">Taxable</th><th className="num">IGST</th><th className="num">CGST</th><th className="num">SGST</th></>;

/** Reports › GSTR-1: the month's sales as the return's tables, what to correct, and the JSON file for the GST portal. */
export function Gstr1Page() {
  const months = Array.from({ length: 24 }, (_, i) => addMonths(thisMonth(), -i));
  const [month, setMonth] = useState(addMonths(thisMonth(), -1)); // the month that is due
  const [section, setSection] = useState('');
  const { data, error, locked } = useReport<Gstr1>(month, () => api.gstr1(month));
  const file = useDownload();

  return (
    <>
      <h1>GSTR-1</h1>
      {locked ? <PlanNeeded what="GSTR-1" /> : (
        <>
          <div className="card toolbar">
            <label>Month
              <select aria-label="Month" value={month} onChange={(e) => { setMonth(e.target.value); setSection(''); file.clear(); }}>
                {months.map((m) => <option key={m} value={m}>{monthName(m)}</option>)}
              </select>
            </label>
            <button type="button" disabled={!data?.canDownload || file.busy} onClick={() => void file.download(() => api.gstr1File(month))}>Download JSON</button>
            {data?.gstin && <span className="hint">{data.company} · {data.gstin}</span>}
          </div>
          {(error ?? file.error) && <p role="alert" className="error">{error ?? file.error}</p>}
          {file.notice && <p role="status" className="ok">{file.notice} Upload it on the GST portal: Returns › GSTR-1 › Prepare offline › Upload, and check the summary there before filing.</p>}
          {!data && !error && <p className="hint">Loading…</p>}
          {data && <Problems problems={data.problems} />}
          {data && data.documents.length === 0 && data.series.length === 0 && (
            <p className="card">Nothing was issued in {monthName(month)}. A month without sales is filed as a nil return on the portal itself.</p>
          )}
          {data && data.sections.length > 0 && (
            <section className="card">
              <h2>Summary</h2>
              <Table label="GSTR-1 summary" head={<><th>Table</th><th>What</th><th className="num">Documents</th>{TAX_HEAD}</>}>
                {data.sections.map((s) => (
                  <tr key={s.key}>
                    <td>{s.table}</td><td>{s.name}</td><td className="num">{num.format(s.documents)}</td>
                    <Money v={s.taxable} /><Money v={s.igst} /><Money v={s.cgst} /><Money v={s.sgst} />
                  </tr>
                ))}
                <tr>
                  <td /><td><strong>{data.total.name}</strong></td><td className="num">{num.format(data.total.documents)}</td>
                  <Money v={data.total.taxable} /><Money v={data.total.igst} /><Money v={data.total.cgst} /><Money v={data.total.sgst} />
                </tr>
              </Table>
            </section>
          )}
          {data && data.documents.length > 0 && (
            <section className="card">
              <div className="toolbar">
                <h2 className="grow">Documents</h2>
                <label>Table
                  <select aria-label="Table" value={section} onChange={(e) => setSection(e.target.value)}>
                    <option value="">All</option>{data.sections.map((s) => <option key={s.key} value={s.key}>{s.table} {s.name}</option>)}
                  </select>
                </label>
              </div>
              <Table label="Documents" head={<><th>Table</th><th>Document</th><th>Date</th><th>Customer</th><th>GSTIN</th><th>Place of supply</th>{TAX_HEAD}<th className="num">Value</th></>}>
                {data.documents.filter((d) => !section || d.section === section).map((d, i) => (
                  <tr key={i}>
                    <td>{data.sections.find((s) => s.key === d.section)?.table}</td>
                    <td><Link to={d.route}>{d.number}</Link>{d.kind === 'Credit Note' && <span className="tag">Credit</span>}</td>
                    <td>{fmtDate(d.date)}</td><td>{d.party}</td><td>{d.gstin ?? '—'}</td><td>{d.placeOfSupply}</td>
                    <Money v={d.taxable} /><Money v={d.igst} /><Money v={d.cgst} /><Money v={d.sgst} /><Money v={d.value} />
                  </tr>
                ))}
              </Table>
            </section>
          )}
          {data && data.hsn.length > 0 && (
            <section className="card">
              <h2>HSN summary (table 12)</h2>
              <Table label="HSN summary" head={<><th>Customers</th><th>HSN / SAC</th><th>Unit</th><th className="num">Quantity</th><th className="num">GST %</th>{TAX_HEAD}</>}>
                {data.hsn.map((h, i) => (
                  <tr key={i}>
                    <td>{h.registered ? 'Registered' : 'Others'}</td><td>{h.hsn || '—'}</td><td>{h.unit}</td><td className="num">{num.format(h.quantity)}</td>
                    <td className="num">{h.taxRate}</td><Money v={h.taxable} /><Money v={h.igst} /><Money v={h.cgst} /><Money v={h.sgst} />
                  </tr>
                ))}
              </Table>
            </section>
          )}
          {data && data.series.length > 0 && (
            <section className="card">
              <h2>Documents issued (table 13)</h2>
              <Table label="Documents issued" head={<><th>Kind</th><th>From</th><th>To</th><th className="num">Numbers</th><th className="num">Cancelled</th></>}>
                {data.series.map((s) => (
                  <tr key={s.kind + s.from}><td>{s.kind}</td><td>{s.from}</td><td>{s.to}</td><td className="num">{num.format(s.total)}</td><td className="num">{num.format(s.cancelled)}</td></tr>
                ))}
              </Table>
            </section>
          )}
        </>
      )}
    </>
  );
}

/** Reports › Tally Upload: the period's accounting documents as two XML files for TallyPrime's Import. */
export function TallyUploadPage() {
  const last = addMonths(thisMonth(), -1);
  const [range, setRange] = useState({ from: `${last}-01`, to: lastDay(last) });
  const ready = range.from !== '' && range.to !== '';
  const { data, error, locked } = useReport<TallyPreview>(ready ? `${range.from}/${range.to}` : null, () => api.tally(range.from, range.to));
  const file = useDownload();
  const change = (r: Partial<typeof range>) => { setRange({ ...range, ...r }); file.clear(); };
  const get = (kind: 'masters' | 'vouchers') => void file.download(() => api.tallyFile(kind, range.from, range.to));
  const canGet = ready && data?.canDownload === true && !file.busy;

  return (
    <>
      <h1>Tally upload</h1>
      {locked ? <PlanNeeded what="Tally upload" /> : (
        <>
          <div className="card toolbar">
            <label>From<input type="date" required value={range.from} max={range.to} onChange={(e) => change({ from: e.target.value })} /></label>
            <label>To<input type="date" required value={range.to} min={range.from} onChange={(e) => change({ to: e.target.value })} /></label>
            <button type="button" disabled={!canGet} onClick={() => get('masters')}>1. Download ledgers</button>
            <button type="button" disabled={!canGet} onClick={() => get('vouchers')}>2. Download vouchers</button>
          </div>
          {(error ?? file.error) && <p role="alert" className="error">{error ?? file.error}</p>}
          {file.notice && <p role="status" className="ok">{file.notice}</p>}
          {ready && !data && !error && <p className="hint">Loading…</p>}
          <section className="card">
            <h2>In TallyPrime</h2>
            <ol>
              <li>Open the company, press Alt+O (Import) › Masters, and choose the ledgers file.</li>
              <li>The first time, open each CGST, SGST and IGST ledger and set its type of duty to GST, and set the voucher types below to manual numbering, so Tally keeps the numbers of this ERP. Enter the opening balances of your bank accounts and cash boxes in Tally yourself.</li>
              <li>Press Alt+O › Transactions, and choose the vouchers file. Import each period once and the periods in order, and take a backup before the first import.</li>
              <li>An advance you set against an invoice or bill after its import stays an advance in Tally: adjust it there too.</li>
            </ol>
          </section>
          {data && <Problems problems={data.problems} />}
          {data && data.vouchers.length === 0 && <p className="card">Nothing to send to Tally in these dates.</p>}
          {data && data.vouchers.length > 0 && (
            <>
              <section className="card">
                <h2>Vouchers</h2>
                <Table label="Voucher types" head={<><th>Voucher type</th><th className="num">Vouchers</th><th className="num">Total</th></>}>
                  {data.types.map((t) => <tr key={t.type}><td>{t.type}</td><td className="num">{num.format(t.count)}</td><Money v={t.total} /></tr>)}
                </Table>
                <Table label="Vouchers" head={<><th>Type</th><th>Number</th><th>Date</th><th>Party or account</th><th className="num">Total</th></>}>
                  {data.vouchers.map((v) => (
                    <tr key={v.id}><td>{v.type}</td><td><Link to={v.route}>{v.number}</Link></td><td>{fmtDate(v.date)}</td><td>{v.party}</td><Money v={v.total} /></tr>
                  ))}
                </Table>
              </section>
              <section className="card">
                <h2>Ledgers</h2>
                <p className="hint">Tally matches ledgers by name. If your Tally company uses other names for these accounts, rename them there to match first.</p>
                <Table label="Ledgers" head={<><th>Ledger</th><th>Group in Tally</th></>}>
                  {data.ledgers.map((l) => <tr key={l.name}><td>{l.name}</td><td>{l.group}</td></tr>)}
                </Table>
              </section>
            </>
          )}
        </>
      )}
    </>
  );
}
