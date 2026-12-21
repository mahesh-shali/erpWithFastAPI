import { useCallback, useEffect, useRef, useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import { api, type Billing, type PlanBundleKey, type PlanCode, type PlanPayment } from '../../api/client';
import { errorText, inr } from '../inventory/format';

const FEATURES: Record<string, string> = {
  'eway-bill': 'E-way bill', 'e-invoice': 'E-invoice', gstr1: 'GSTR-1', 'tally-upload': 'Tally upload',
  'bank-transactions': 'Bank transactions (generate bills and pay bills in Accounts)',
};
/** Test mode: the screen on which the plan makes a difference. */
const WHERE: Record<string, string> = {
  'eway-bill': 'Sales › an issued invoice › E-Way Bill', 'e-invoice': 'Sales › an issued invoice › E-Invoice', gstr1: 'Reports › GST & Tally › GSTR-1',
  'tally-upload': 'Reports › GST & Tally › Tally Upload', 'bank-transactions': 'Accounts › Receipts, Payments, Expense Bills',
};
const PLANS: Record<PlanCode, string> = { Free: 'Free', Pro: 'Pro', ProMax: 'Pro Max' };
const BUNDLES: Record<PlanBundleKey, string> = { 'gst-documents': 'E-way bill and e-invoice', 'gst-filing': 'GSTR-1 and Tally upload' };
const day = (iso: string) => new Date(iso).toLocaleDateString('en-IN', { dateStyle: 'medium', timeZone: 'Asia/Kolkata' });
const planName = (p: { plan: PlanCode; bundle: PlanBundleKey | null }) => PLANS[p.plan] + (p.bundle ? ` (${BUNDLES[p.bundle]})` : '');

/** Settings › Plan & billing: the plan in force, paying for Pro / Pro Max, and the GST provider login. */
export function BillingTab() {
  const [billing, setBilling] = useState<Billing | null>(null);
  const [bundle, setBundle] = useState<PlanBundleKey>('gst-documents');
  const [paying, setPaying] = useState<PlanPayment | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [query, setQuery] = useSearchParams();
  const returned = query.get('payment');
  const checking = useRef(false);

  const load = useCallback(async () => {
    const b = await api.billing();
    setBilling(b);
    const running = b.active.find((a) => a.plan === 'Pro')?.bundle;
    if (running) setBundle(running);
    return b;
  }, []);

  /** Asks the API (which asks the payment provider) whether the payment was made. quiet = don't say "not yet". */
  const check = useCallback(async (id: string, quiet = false) => {
    if (checking.current) return;
    checking.current = true;
    if (!quiet) { setBusy(true); setError(null); setNotice(null); }
    try {
      const p = await api.syncPayment(id);
      if (p.status === 'Paid') {
        setPaying(null);
        setError(null);
        setNotice(`Payment received. ${planName(p)} is active until ${day(p.periodEnd!)}.`);
      } else if (p.status === 'Expired') {
        setPaying(null);
        if (!quiet) setNotice('That payment page has expired. Nothing was charged; start again if you like.');
      } else {
        setPaying(p);
        if (!quiet) setNotice('The payment has not arrived yet. If you have paid, check again in a minute.');
      }
      await load();
    } catch (e) {
      if (!quiet) setError(errorText(e));
    } finally {
      checking.current = false;
      if (!quiet) setBusy(false);
    }
  }, [load]);

  useEffect(() => {
    if (returned) {
      setQuery({}, { replace: true }); // a reload or a bookmark shouldn't ask again
      void check(returned);
      return;
    }
    load().then((b) => {
      const open = b.payments.find((p) => p.status === 'Created' && p.paymentUrl);
      if (open) void check(open.id, true);
    }).catch((e) => setError(errorText(e)));
    // Once, when the tab opens.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  // Coming back from the payment page in the other tab.
  useEffect(() => {
    if (!paying) return;
    const onFocus = () => void check(paying.id, true);
    window.addEventListener('focus', onFocus);
    return () => window.removeEventListener('focus', onFocus);
  }, [paying, check]);

  async function choose(plan: PlanCode) {
    setBusy(true);
    setError(null);
    setNotice(null);
    try {
      setPaying(await api.checkout(plan, plan === 'Pro' ? bundle : null));
    } catch (e) {
      setError(errorText(e));
      await load().catch(() => undefined);
    } finally {
      setBusy(false);
    }
  }

  async function backToFree() {
    setBusy(true);
    setError(null);
    setNotice(null);
    try {
      setBilling(await api.endTestPlans());
      setPaying(null);
      setNotice('Your organization is on Free again.');
    } catch (e) {
      setError(errorText(e));
    } finally {
      setBusy(false);
    }
  }

  if (!billing) return error ? <p role="alert" className="error">{error}</p> : <p className="hint">Loading…</p>;
  const available = new Map(billing.features.map((f) => [f.key, f.available]));
  const feature = (k: string) => <li key={k}>{FEATURES[k] ?? k}{!available.get(k) && <span className="tag warn">Coming soon</span>}</li>;
  const offer = (plan: PlanCode) => billing.offers.find((o) => o.plan === plan)!;
  const price = (plan: PlanCode) => (
    <p><strong className="plan-price">{inr.format(offer(plan).amount)}</strong> for {billing.periodDays} days
      <span className="hint"> + {billing.gstPercent}% GST = {inr.format(offer(plan).total)}</span></p>
  );
  const label = (plan: PlanCode) => (billing.plan === plan ? `Renew ${PLANS[plan]}` : `Choose ${PLANS[plan]}`);
  const closed = busy || !billing.paymentsReady;

  return (
    <>
      {error && <p role="alert" className="error">{error}</p>}
      {notice && <p role="status" className="ok">{notice}</p>}
      <p>Your plan: <strong>{PLANS[billing.plan]}</strong>{billing.validUntil && <> until {day(billing.validUntil)}</>}
        {billing.testMode && billing.paymentsReady && <span className="tag warn">Test mode: no money is taken</span>}</p>
      {!billing.paymentsReady && <p className="hint">Payments are not set up on this server yet.</p>}

      {billing.testMode && billing.paymentsReady && (
        <section className="card" aria-label="Test mode">
          <h2>Test mode</h2>
          <p>Try each plan without paying. {billing.provider === 'Razorpay'
            ? 'On the Razorpay page type the mobile number 9000090000, choose Netbanking, any bank, then Success. (Failure shows what a refused payment looks like.)'
            : 'Payments are simulated: every payment succeeds.'}</p>
          <div className="table-wrap">
            <table aria-label="What your plan opens">
              <thead><tr><th>Feature</th><th>On your plan now</th><th>Where to look</th></tr></thead>
              <tbody>{billing.features.map((f) => (
                <tr key={f.key}><td>{FEATURES[f.key] ?? f.key}</td><td>{f.unlocked ? <span className="tag ok">Open</span> : <span className="tag warn">Locked</span>}</td><td>{WHERE[f.key]}</td></tr>
              ))}</tbody>
            </table>
          </div>
          {billing.plan !== 'Free' && <p><button type="button" disabled={busy} onClick={() => void backToFree()}>Back to Free</button></p>}
        </section>
      )}

      {paying?.paymentUrl && (
        <section className="card" aria-label="Payment">
          <h2>Pay {inr.format(paying.total)} for {planName(paying)}</h2>
          {/* A simulated payment has no page of its own (its link is this screen), and the desktop app opens only https links. */}
          {billing.provider === 'Simulated'
            ? <p>Payments are simulated on this server, so there is no payment page: check the payment and it is received.</p>
            : <p>The payment page opens in a new tab. Your plan starts as soon as the payment is received.</p>}
          <div className="row-actions">
            {billing.provider !== 'Simulated' && (
              <a className="button" href={paying.paymentUrl} target="_blank" rel="noopener noreferrer">Open the payment page</a>
            )}
            <button type="button" disabled={busy} onClick={() => void check(paying.id)}>{busy ? 'Checking…' : "I've paid: check now"}</button>
            <button type="button" className="link" onClick={() => setPaying(null)}>Not now</button>
          </div>
        </section>
      )}

      <div className="plans">
        <section className="card" aria-label="Free plan">
          <h2>Free</h2>
          <p><strong className="plan-price">{inr.format(0)}</strong></p>
          <ul><li>The whole ERP: sales, purchase, production, inventory</li><li>No e-way bill or e-invoice</li></ul>
        </section>
        <section className="card" aria-label="Pro plan">
          <h2>Pro</h2>
          {price('Pro')}
          <fieldset className="plan-options"><legend>Choose one</legend>
            {billing.bundles.map((b) => (
              <label key={b.key} className="check">
                <input type="radio" name="bundle" checked={bundle === b.key} disabled={!b.available || billing.plan === 'Pro'} onChange={() => setBundle(b.key)} />
                {' '}{BUNDLES[b.key]}{!b.available && <span className="tag warn">Coming soon</span>}
              </label>
            ))}
          </fieldset>
          {billing.plan !== 'ProMax' && <button type="button" disabled={closed} onClick={() => void choose('Pro')}>{label('Pro')}</button>}
        </section>
        <section className="card" aria-label="Pro Max plan">
          <h2>Pro Max</h2>
          {price('ProMax')}
          <ul>{billing.features.map((f) => feature(f.key))}</ul>
          {billing.plan === 'Pro' && <p className="hint">Starts at once. The days left on Pro are not refunded.</p>}
          <button type="button" disabled={closed} onClick={() => void choose('ProMax')}>{label('ProMax')}</button>
        </section>
      </div>

      <GspCard billing={billing} onChanged={() => void load()} />

      {billing.payments.length > 0 && (
        <section className="card">
          <h2>Payments</h2>
          <table aria-label="Payments">
            <thead><tr><th>Date</th><th>Plan</th><th className="num">Price</th><th className="num">GST</th><th className="num">Total</th><th>Status</th><th>Period</th><th>Payment id</th></tr></thead>
            <tbody>
              {billing.payments.map((p) => (
                <tr key={p.id}>
                  <td>{day(p.createdAt)}</td><td>{planName(p)}</td><td className="num">{inr.format(p.amount)}</td><td className="num">{inr.format(p.taxAmount)}</td>
                  <td className="num">{inr.format(p.total)}</td><td>{p.status === 'Created' ? 'Waiting' : p.status}</td>
                  <td>{p.periodStart && p.periodEnd ? `${day(p.periodStart)} to ${day(p.periodEnd)}` : '—'}</td><td>{p.providerPaymentId ?? '—'}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </section>
      )}
    </>
  );
}

/** The organization's own ClearTax token. It can be replaced or removed, never read back. */
function GspCard({ billing, onChanged }: { billing: Billing; onChanged: () => void }) {
  const { gsp } = billing;
  const [token, setToken] = useState('');
  const [message, setMessage] = useState<{ ok: boolean; text: string } | null>(null);
  const run = (text: string, work: () => Promise<void>) => work()
    .then(() => { setToken(''); setMessage({ ok: true, text }); onChanged(); })
    .catch((e) => setMessage({ ok: false, text: errorText(e) }));

  return (
    <section className="card" aria-label="GST provider">
      <h2>GST provider (ClearTax){gsp.testMode && gsp.configured && <span className="tag warn">Test mode</span>}</h2>
      {gsp.simulated ? <p>E-invoices and e-way bills are simulated on this server: the numbers are made up and have no legal value.</p>
        : !gsp.configured ? <p>The connection to the GST provider is not set up on this server yet.</p> : (
          <form onSubmit={(e) => { e.preventDefault(); void run('Token saved.', () => api.saveGspToken(token.trim())); }}>
            <p>{gsp.hasToken ? `Connected. Token saved on ${day(gsp.updatedAt!)}.` : 'E-invoices and e-way bills are registered with your own ClearTax account.'}</p>
            <label>{gsp.hasToken ? 'New access token' : 'Access token'}
              <input type="password" autoComplete="off" required minLength={8} maxLength={2000} value={token} onChange={(e) => setToken(e.target.value)} /></label>
            <div className="row-actions">
              <button>Save token</button>
              {gsp.hasToken && <button type="button" className="link danger" onClick={() => confirm('Remove the GST provider token?') && void run('Token removed.', api.deleteGspToken)}>Remove</button>}
            </div>
          </form>
        )}
      {message && <p role={message.ok ? 'status' : 'alert'} className={message.ok ? 'ok' : 'error'}>{message.text}</p>}
      <p className="hint">Your GSTIN, address, city and PIN code come from Settings › Company.</p>
    </section>
  );
}
