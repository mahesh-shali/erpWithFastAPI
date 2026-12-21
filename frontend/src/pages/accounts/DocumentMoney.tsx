import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { api, type MoneyKind, type Settlement, type SettlementKind } from '../../api/client';
import { usePermissions } from '../../auth/PermissionsContext';
import { errorText, fmtDate, inr } from '../inventory/format';
import { MONEY_ROUTE } from './shared';

/** On an issued invoice or booked bill: what was paid, what is still open, and the way to record the rest. */
export function DocumentMoney({ kind, id, partyId }: { kind: SettlementKind; id: string; partyId: string }) {
  const { can } = usePermissions();
  const side: MoneyKind = kind === 'sales-invoice' || kind === 'labour-invoice' ? 'receipts' : 'payments';
  const allowed = can(side, 'read');
  const [data, setData] = useState<Settlement | null>(null);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => {
    if (!allowed) return;
    let alive = true;
    api.settlement(side, kind, id).then((d) => alive && setData(d)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [allowed, side, kind, id]);

  if (!allowed) return null;
  const receipts = side === 'receipts';
  const done = receipts ? 'Received' : 'Paid';
  return (
    <section className="card" aria-label={receipts ? 'Receipts' : 'Payments'}>
      <div className="page-head">
        <h2>{receipts ? 'Receipts' : 'Payments'}</h2>
        {data && data.outstanding > 0 && can(side, 'write') && (
          <Link className="button" to={`${MONEY_ROUTE[side]}/new?partyId=${partyId}&documentId=${id}`}>{receipts ? 'Record receipt' : 'Pay'}</Link>
        )}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      {data && (
        <p>
          {data.outstanding > 0 ? <><strong>{inr.format(data.outstanding)}</strong> still {receipts ? 'to come' : 'to pay'}.</>
            : data.outstanding < 0
              ? <>{done} <strong>{inr.format(-data.outstanding)}</strong> too much: open the {receipts ? 'receipt' : 'payment'} and adjust it.</>
              : <>{done} in full.</>}
          <span className="hint"> Total {inr.format(data.total)}
            {data.noted > 0 && ` − ${receipts ? 'credit' : 'debit'} notes ${inr.format(data.noted)}`}
            {data.settled > 0 && ` − settled ${inr.format(data.settled)}`}</span>
        </p>
      )}
      {data && data.entries.length > 0 && (
        <ul>
          {data.entries.map((e) => (
            <li key={e.id}>
              <Link to={`${MONEY_ROUTE[side]}/${e.id}`}>{e.number}</Link> · {fmtDate(e.date)} · {inr.format(e.amount)}
              {e.deduction > 0 && ` + ${inr.format(e.deduction)} TDS / deduction`}
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}
