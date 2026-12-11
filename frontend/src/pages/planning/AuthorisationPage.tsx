import { useCallback, useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { api, type ApprovalType, type PendingApproval } from '../../api/client';
import { usePermissions } from '../../auth/PermissionsContext';
import { errorText, fmtDate, inr } from '../inventory/format';

/**
 * Planning › Authorisation: the common approval screen. Every document waiting for approval, of every type
 * (Purchase Orders now; Sales P.O., quotations and leave as they are built). Authorize / Reject need Update here.
 */
export function AuthorisationPage() {
  const { can } = usePermissions();
  const canDecide = can('authorisation', 'update');
  const [types, setTypes] = useState<ApprovalType[]>([]);
  const [type, setType] = useState('');
  const [rows, setRows] = useState<PendingApproval[] | null>(null);
  const [rejecting, setRejecting] = useState<{ key: string; reason: string } | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  const load = useCallback(async () => {
    try {
      const [t, r] = await Promise.all([api.approvalTypes(), api.pendingApprovals(type)]);
      setTypes(t);
      setRows(r);
    } catch (e) {
      setError(errorText(e));
    }
  }, [type]);
  useEffect(() => { void load(); }, [load]);

  async function decide(row: PendingApproval, reason: string | null) {
    setBusy(true);
    setError(null);
    setNotice(null);
    try {
      const r = reason === null ? await api.approve(row.type, row.id) : await api.reject(row.type, row.id, reason);
      setNotice(`${r.number} ${r.approvalStatus === 'Authorized' ? 'authorized' : 'rejected'}.`);
      setRejecting(null);
      await load();
    } catch (e) {
      setError(errorText(e));
      await load(); // someone else may have decided first
    } finally {
      setBusy(false);
    }
  }

  const key = (r: PendingApproval) => `${r.type}:${r.id}`;
  return (
    <>
      <div className="page-head"><h1>Authorisation</h1></div>
      {error && <p role="alert" className="error">{error}</p>}
      {notice && <p role="status" className="ok">{notice}</p>}
      <div className="card toolbar">
        <label>Approval type
          <select aria-label="Approval type" value={type} onChange={(e) => setType(e.target.value)}>
            <option value="">All types</option>
            {types.map((t) => <option key={t.type} value={t.type}>{t.name} ({t.pending})</option>)}
          </select>
        </label>
        {!canDecide && <p className="hint">You can see what waits for approval; authorizing needs the Update right on Authorisation.</p>}
      </div>
      <div className="card table-wrap">
        <table aria-label="Pending approvals">
          <thead>
            <tr><th>Type</th><th>Number</th><th>Date</th><th>Party</th><th className="num">Amount</th><th>Raised by</th>
              {canDecide && <th />}</tr>
          </thead>
          <tbody>
            {rows?.map((r) => (
              <tr key={key(r)}>
                <td>{r.typeName}</td>
                <td><Link to={r.route}>{r.number}</Link></td>
                <td>{fmtDate(r.date)}</td><td>{r.party}</td><td className="num">{inr.format(r.amount)}</td>
                <td>{r.createdBy ?? '—'}</td>
                {canDecide && (
                  <td className="row-actions">
                    {rejecting?.key === key(r) ? (
                      <form aria-label={`Reject ${r.number}`} className="inline" onSubmit={(e) => { e.preventDefault(); void decide(r, rejecting.reason.trim()); }}>
                        <input aria-label="Reason" placeholder="Reason" required minLength={3} maxLength={500} value={rejecting.reason}
                          onChange={(e) => setRejecting({ key: key(r), reason: e.target.value })} />
                        <button className="danger" disabled={busy}>Reject</button>
                        <button type="button" className="link" onClick={() => setRejecting(null)}>Cancel</button>
                      </form>
                    ) : (
                      <>
                        <button disabled={busy} onClick={() => decide(r, null)} aria-label={`Authorize ${r.number}`}>Authorize</button>
                        <button className="link danger" disabled={busy} aria-label={`Reject ${r.number}`}
                          onClick={() => setRejecting({ key: key(r), reason: '' })}>Reject</button>
                      </>
                    )}
                  </td>
                )}
              </tr>
            ))}
          </tbody>
        </table>
        {rows && rows.length === 0 && <p className="hint">Nothing waits for approval.</p>}
      </div>
    </>
  );
}
