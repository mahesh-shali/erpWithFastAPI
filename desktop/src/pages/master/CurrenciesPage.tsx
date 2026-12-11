import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { api, type Currency, type CurrencyRate } from '../../api/client';
import { usePermissions } from '../../auth/PermissionsContext';
import { errorText, fmtDate } from '../inventory/format';

const PAGE = 'currencies';
const today = () => new Date().toISOString().slice(0, 10);

/**
 * Master › General › Currencies ("Currency" and "Currency Today"): the foreign currencies export invoices are billed in, and
 * the rupee rate of each by date. An export invoice takes the latest rate on or before its date unless one is typed on it.
 * The rupee is the home currency and is never listed.
 */
export function CurrenciesPage() {
  const { can } = usePermissions();
  const [rows, setRows] = useState<Currency[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [editing, setEditing] = useState<Currency | 'new' | null>(null);
  const [ratesOf, setRatesOf] = useState<Currency | null>(null);
  const [busy, setBusy] = useState(false);

  const load = useCallback(async () => {
    try { setRows(await api.currencies()); setError(null); } catch (e) { setError(errorText(e)); }
  }, []);
  useEffect(() => { void load(); }, [load]);

  async function run(work: () => Promise<unknown>) {
    setBusy(true);
    try { await work(); await load(); } catch (e) { setError(errorText(e)); } finally { setBusy(false); }
  }

  return (
    <>
      <div className="page-head">
        <h1>Currencies</h1>
        {can(PAGE, 'write') && editing === null && <button onClick={() => setEditing('new')}>Add currency</button>}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      {editing !== null && (
        <CurrencyForm currency={editing === 'new' ? null : editing}
          onDone={async (saved) => { setEditing(null); if (saved) await load(); }} />
      )}
      <div className="card table-wrap">
        <table aria-label="Currencies">
          <thead><tr><th>Code</th><th>Name</th><th>Symbol</th><th className="num">Rate today (₹)</th><th>Rate date</th><th>Status</th><th /></tr></thead>
          <tbody>
            {rows?.map((c) => (
              <tr key={c.id}>
                <td>{c.code}</td><td>{c.name}</td><td>{c.symbol ?? '—'}</td>
                <td className="num">{c.latestRate ?? '—'}</td><td>{c.latestRateDate ? fmtDate(c.latestRateDate) : '—'}</td>
                <td>{c.isActive ? 'Active' : <span className="badge">Inactive</span>}</td>
                <td className="row-actions">
                  <button className="link" onClick={() => setRatesOf(c)}>Rates</button>
                  {can(PAGE, 'update') && <button className="link" disabled={busy} onClick={() => setEditing(c)}>Edit</button>}
                  {can(PAGE, 'delete') && (
                    <button className="link danger" disabled={busy} onClick={() => confirm(`Delete ${c.code} and its rates?`)
                      && run(async () => { await api.deleteCurrency(c.id); if (ratesOf?.id === c.id) setRatesOf(null); })}>Delete</button>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
        {rows && rows.length === 0 && <p className="hint">No currencies yet. Add one (USD, EUR…) before raising an export invoice.</p>}
      </div>
      {ratesOf && <RatesPanel key={ratesOf.id} currency={ratesOf} onChanged={load} onClose={() => setRatesOf(null)} />}
    </>
  );
}

function CurrencyForm({ currency, onDone }: { currency: Currency | null; onDone: (saved: boolean) => Promise<void> }) {
  const [form, setForm] = useState({
    code: currency?.code ?? '', name: currency?.name ?? '', symbol: currency?.symbol ?? '', isActive: currency?.isActive ?? true,
  });
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    const body = { code: form.code.trim().toUpperCase(), name: form.name.trim(), symbol: form.symbol.trim() || null, isActive: form.isActive };
    try {
      await (currency ? api.updateCurrency(currency.id, body) : api.createCurrency(body));
      await onDone(true);
    } catch (err) { setError(errorText(err)); setBusy(false); }
  }
  return (
    <form className="card form-grid" onSubmit={submit} aria-label={currency ? 'Edit currency' : 'Add currency'}>
      <h2>{currency ? `Edit ${currency.code}` : 'Add a currency'}</h2>
      <label>Code<input required pattern="[A-Za-z]{3}" maxLength={3} placeholder="USD" value={form.code}
        onChange={(e) => setForm({ ...form, code: e.target.value })} /></label>
      <label>Name<input required maxLength={100} placeholder="US Dollar" value={form.name}
        onChange={(e) => setForm({ ...form, name: e.target.value })} /></label>
      <label>Symbol<input maxLength={5} placeholder="$" value={form.symbol} onChange={(e) => setForm({ ...form, symbol: e.target.value })} /></label>
      <label className="check-label"><input type="checkbox" checked={form.isActive}
        onChange={(e) => setForm({ ...form, isActive: e.target.checked })} /> Active</label>
      <div className="actions">
        <button disabled={busy}>{busy ? 'Saving…' : 'Save'}</button>
        <button type="button" className="link" onClick={() => onDone(false)}>Cancel</button>
        {error && <span role="alert" className="error">{error}</span>}
      </div>
    </form>
  );
}

/** "Currency Today": the rupee rate per date. Saving a date that already has a rate replaces it. */
function RatesPanel({ currency, onChanged, onClose }: { currency: Currency; onChanged: () => Promise<void>; onClose: () => void }) {
  const { can } = usePermissions();
  const [rates, setRates] = useState<CurrencyRate[] | null>(null);
  const [form, setForm] = useState({ rateDate: today(), rate: '' });
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const load = useCallback(async () => {
    try { setRates(await api.currencyRates(currency.id)); } catch (e) { setError(errorText(e)); }
  }, [currency.id]);
  useEffect(() => { void load(); }, [load]);

  async function run(work: () => Promise<unknown>) {
    setBusy(true);
    try { await work(); setError(null); await load(); await onChanged(); } catch (e) { setError(errorText(e)); } finally { setBusy(false); }
  }
  return (
    <section className="card" aria-label={`${currency.code} rates`}>
      <div className="page-head">
        <h2>{currency.code} rates (₹ per {currency.symbol ?? currency.code})</h2>
        <button className="link" onClick={onClose}>Close</button>
      </div>
      {can(PAGE, 'update') && (
        <form className="toolbar" onSubmit={(e) => { e.preventDefault(); void run(async () => {
          await api.setCurrencyRate(currency.id, form.rateDate || null, Number(form.rate)); setForm({ ...form, rate: '' }); }); }}>
          <label>Date<input type="date" required max={today()} value={form.rateDate} onChange={(e) => setForm({ ...form, rateDate: e.target.value })} /></label>
          <label>Rate (₹)<input aria-label="Rate" type="number" min={0.0001} step="any" required value={form.rate}
            onChange={(e) => setForm({ ...form, rate: e.target.value })} /></label>
          <button disabled={busy}>Save rate</button>
        </form>
      )}
      {error && <p role="alert" className="error">{error}</p>}
      <table aria-label={`${currency.code} rate history`}>
        <thead><tr><th>Date</th><th className="num">Rate (₹)</th><th /></tr></thead>
        <tbody>
          {rates?.map((r) => (
            <tr key={r.id}>
              <td>{fmtDate(r.rateDate)}</td><td className="num">{r.rate}</td>
              <td className="row-actions">
                {can(PAGE, 'delete') && (
                  <button className="link danger" disabled={busy} onClick={() => run(() => api.deleteCurrencyRate(currency.id, r.id))}>Delete</button>
                )}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
      {rates && rates.length === 0 && <p className="hint">No rates yet.</p>}
    </section>
  );
}
