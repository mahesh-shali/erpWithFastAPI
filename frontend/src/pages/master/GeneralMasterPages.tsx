import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { api, TERM_KINDS, type RejectionReason, type StandardTerm, type TermKind } from '../../api/client';
import { usePermissions } from '../../auth/PermissionsContext';
import { errorText } from '../inventory/format';

const REASON_PAGE = 'rejection-reasons';
const TERM_PAGE = 'terms';

/** Master › General › Rejection Reasons: suggested on Incoming Inspection, which keeps its own copy of the text. */
export function RejectionReasonsPage() {
  const { can } = usePermissions();
  const [rows, setRows] = useState<RejectionReason[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [editing, setEditing] = useState<RejectionReason | 'new' | null>(null);

  const load = useCallback(async () => {
    try { setRows(await api.rejectionReasons()); setError(null); } catch (e) { setError(errorText(e)); }
  }, []);
  useEffect(() => { void load(); }, [load]);

  async function remove(r: RejectionReason) {
    if (!confirm(`Delete "${r.name}"? Recorded inspections keep it.`)) return;
    try { await api.deleteRejectionReason(r.id); await load(); } catch (e) { setError(errorText(e)); }
  }

  return (
    <>
      <div className="page-head">
        <h1>Rejection reasons</h1>
        {can(REASON_PAGE, 'write') && editing === null && <button onClick={() => setEditing('new')}>Add reason</button>}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      {editing !== null && (
        <ReasonForm key={editing === 'new' ? 'new' : editing.id} reason={editing === 'new' ? null : editing}
          onDone={async (saved) => { setEditing(null); if (saved) await load(); }} />
      )}
      <div className="card table-wrap">
        <table aria-label="Rejection reasons">
          <thead><tr><th>Reason</th><th>Status</th><th /></tr></thead>
          <tbody>
            {rows?.map((r) => (
              <tr key={r.id}>
                <td>{r.name}</td>
                <td>{r.isActive ? 'Active' : <span className="badge">Inactive</span>}</td>
                <td className="row-actions">
                  {can(REASON_PAGE, 'update') && <button className="link" onClick={() => setEditing(r)}>Edit</button>}
                  {can(REASON_PAGE, 'delete') && <button className="link danger" onClick={() => remove(r)}>Delete</button>}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
        {rows && rows.length === 0 && <p className="hint">No reasons yet. Examples: Dimension out of tolerance, Surface damage, Rust, Wrong material.</p>}
      </div>
    </>
  );
}

function ReasonForm({ reason, onDone }: { reason: RejectionReason | null; onDone: (saved: boolean) => Promise<void> }) {
  const [form, setForm] = useState({ name: reason?.name ?? '', isActive: reason?.isActive ?? true });
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    try {
      await api.saveRejectionReason({ name: form.name.trim(), isActive: form.isActive }, reason?.id);
      await onDone(true);
    } catch (err) { setError(errorText(err)); setBusy(false); }
  }
  return (
    <form className="card form-grid" onSubmit={submit} aria-label={reason ? 'Edit reason' : 'Add reason'}>
      <h2>{reason ? 'Edit reason' : 'Add reason'}</h2>
      <label className="span-all">Reason<input required maxLength={200} value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} /></label>
      <label className="check-label"><input type="checkbox" checked={form.isActive} onChange={(e) => setForm({ ...form, isActive: e.target.checked })} /> Active</label>
      <div className="actions">
        <button disabled={busy}>{busy ? 'Saving…' : 'Save'}</button>
        <button type="button" className="link" onClick={() => onDone(false)}>Cancel</button>
        {error && <span role="alert" className="error">{error}</span>}
      </div>
    </form>
  );
}

/**
 * Master › General › Terms & Conditions: standard payment terms (quotations, proforma invoices, purchase orders) and delivery
 * terms (quotations, purchase orders). Documents keep their own copy of the text.
 */
export function TermsPage() {
  const { can } = usePermissions();
  const [rows, setRows] = useState<StandardTerm[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [editing, setEditing] = useState<StandardTerm | 'new' | null>(null);

  const load = useCallback(async () => {
    try { setRows(await api.terms()); setError(null); } catch (e) { setError(errorText(e)); }
  }, []);
  useEffect(() => { void load(); }, [load]);

  async function remove(t: StandardTerm) {
    if (!confirm(`Delete "${t.text}"? Documents that use it keep it.`)) return;
    try { await api.deleteTerm(t.id); await load(); } catch (e) { setError(errorText(e)); }
  }

  return (
    <>
      <div className="page-head">
        <h1>Terms &amp; conditions</h1>
        {can(TERM_PAGE, 'write') && editing === null && <button onClick={() => setEditing('new')}>Add term</button>}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      {editing !== null && (
        <TermForm key={editing === 'new' ? 'new' : editing.id} term={editing === 'new' ? null : editing}
          onDone={async (saved) => { setEditing(null); if (saved) await load(); }} />
      )}
      <div className="card table-wrap">
        <table aria-label="Terms and conditions">
          <thead><tr><th>For</th><th>Term</th><th>Status</th><th /></tr></thead>
          <tbody>
            {rows?.map((t) => (
              <tr key={t.id}>
                <td>{t.kind}</td><td>{t.text}</td>
                <td>{t.isActive ? 'Active' : <span className="badge">Inactive</span>}</td>
                <td className="row-actions">
                  {can(TERM_PAGE, 'update') && <button className="link" onClick={() => setEditing(t)}>Edit</button>}
                  {can(TERM_PAGE, 'delete') && <button className="link danger" onClick={() => remove(t)}>Delete</button>}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
        {rows && rows.length === 0 && <p className="hint">No terms yet. Examples: 30% advance, balance before dispatch (Payment); Ex-works, packing extra (Delivery).</p>}
      </div>
    </>
  );
}

function TermForm({ term, onDone }: { term: StandardTerm | null; onDone: (saved: boolean) => Promise<void> }) {
  const [form, setForm] = useState({ kind: (term?.kind ?? 'Payment') as TermKind, text: term?.text ?? '', isActive: term?.isActive ?? true });
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    try {
      await api.saveTerm({ kind: form.kind, text: form.text.trim(), isActive: form.isActive }, term?.id);
      await onDone(true);
    } catch (err) { setError(errorText(err)); setBusy(false); }
  }
  return (
    <form className="card form-grid" onSubmit={submit} aria-label={term ? 'Edit term' : 'Add term'}>
      <h2>{term ? 'Edit term' : 'Add term'}</h2>
      <label>For
        <select aria-label="For" value={form.kind} onChange={(e) => setForm({ ...form, kind: e.target.value as TermKind })}>
          {TERM_KINDS.map((k) => <option key={k}>{k}</option>)}
        </select>
      </label>
      <label className="span-all">Term<input required maxLength={200} value={form.text} onChange={(e) => setForm({ ...form, text: e.target.value })} /></label>
      <label className="check-label"><input type="checkbox" checked={form.isActive} onChange={(e) => setForm({ ...form, isActive: e.target.checked })} /> Active</label>
      <div className="actions">
        <button disabled={busy}>{busy ? 'Saving…' : 'Save'}</button>
        <button type="button" className="link" onClick={() => onDone(false)}>Cancel</button>
        {error && <span role="alert" className="error">{error}</span>}
      </div>
    </form>
  );
}
