import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { api, type ChecklistKind, type ChecklistQuestion } from '../../api/client';
import { usePermissions } from '../../auth/PermissionsContext';
import { errorText } from '../inventory/format';

const PAGE = 'checklists';
const KINDS: { kind: ChecklistKind; use: string }[] = [
  { kind: 'Feasibility', use: 'answered on a customer enquiry before it is quoted' },
  { kind: 'Contract Review', use: 'answered on a customer P.O. before it is accepted' },
  { kind: 'Risk Analysis', use: 'answered on a customer P.O. with the contract review' },
];

/**
 * Master › General › Checklists: the questions of the feasibility study, contract review and risk analysis. Documents keep
 * a copy of each question they answered, so editing or deactivating one here never changes what was recorded.
 */
export function ChecklistsPage() {
  const { can } = usePermissions();
  const [kind, setKind] = useState<ChecklistKind>('Feasibility');
  const [rows, setRows] = useState<ChecklistQuestion[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [editing, setEditing] = useState<ChecklistQuestion | 'new' | null>(null);
  const [busy, setBusy] = useState(false);

  const load = useCallback(async () => {
    try { setRows(await api.checklists(kind)); setError(null); } catch (e) { setError(errorText(e)); }
  }, [kind]);
  useEffect(() => { setRows(null); setEditing(null); void load(); }, [load]);

  async function run(work: () => Promise<unknown>) {
    setBusy(true);
    try { await work(); await load(); } catch (e) { setError(errorText(e)); } finally { setBusy(false); }
  }
  const use = KINDS.find((k) => k.kind === kind)!.use;
  const nextOrder = rows && rows.length ? Math.max(...rows.map((r) => r.sortOrder)) + 10 : 10;

  return (
    <>
      <div className="page-head">
        <h1>Checklists</h1>
        {can(PAGE, 'write') && editing === null && <button onClick={() => setEditing('new')}>Add question</button>}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      <div className="card toolbar">
        <label>Checklist
          <select aria-label="Checklist" value={kind} onChange={(e) => setKind(e.target.value as ChecklistKind)}>
            {KINDS.map((k) => <option key={k.kind}>{k.kind}</option>)}
          </select>
        </label>
        <span className="hint">{kind}: {use}. A “No” answer always needs a remark.</span>
      </div>
      {editing !== null && (
        <QuestionForm kind={kind} question={editing === 'new' ? null : editing} nextOrder={nextOrder}
          onDone={async (saved) => { setEditing(null); if (saved) await load(); }} />
      )}
      <div className="card table-wrap">
        <table aria-label={`${kind} questions`}>
          <thead><tr><th className="num">Order</th><th>Question</th><th>Status</th><th /></tr></thead>
          <tbody>
            {rows?.map((q) => (
              <tr key={q.id}>
                <td className="num">{q.sortOrder}</td><td>{q.question}</td>
                <td>{q.isActive ? 'Active' : <span className="badge">Inactive</span>}</td>
                <td className="row-actions">
                  {can(PAGE, 'update') && <button className="link" disabled={busy} onClick={() => setEditing(q)}>Edit</button>}
                  {can(PAGE, 'update') && (
                    <button className="link" disabled={busy} onClick={() => run(() => api.updateChecklistQuestion(q.id,
                      { kind: q.kind, question: q.question, sortOrder: q.sortOrder, isActive: !q.isActive }))}>
                      {q.isActive ? 'Deactivate' : 'Activate'}
                    </button>
                  )}
                  {can(PAGE, 'delete') && (
                    <button className="link danger" disabled={busy} onClick={() => confirm('Delete this question? Documents keep their copy of it.')
                      && run(() => api.deleteChecklistQuestion(q.id))}>Delete</button>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
        {rows && rows.length === 0 && (
          <div className="hint">
            <p>No {kind.toLowerCase()} questions yet.</p>
            {can(PAGE, 'write') && (
              <button disabled={busy} onClick={() => run(() => api.addStandardChecklist(kind))}>Add standard questions</button>
            )}
          </div>
        )}
      </div>
    </>
  );
}

function QuestionForm({ kind, question, nextOrder, onDone }: {
  kind: ChecklistKind; question: ChecklistQuestion | null; nextOrder: number; onDone: (saved: boolean) => Promise<void>;
}) {
  const [form, setForm] = useState({
    question: question?.question ?? '', sortOrder: String(question?.sortOrder ?? nextOrder), isActive: question?.isActive ?? true,
  });
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    const body = { kind, question: form.question.trim(), sortOrder: Number(form.sortOrder), isActive: form.isActive };
    try {
      await (question ? api.updateChecklistQuestion(question.id, body) : api.createChecklistQuestion(body));
      await onDone(true);
    } catch (err) { setError(errorText(err)); setBusy(false); }
  }
  return (
    <form className="card form-grid" onSubmit={submit} aria-label={question ? 'Edit question' : 'Add question'}>
      <h2>{question ? 'Edit question' : `Add a ${kind.toLowerCase()} question`}</h2>
      <label className="span-all">Question<input required minLength={3} maxLength={300} value={form.question}
        onChange={(e) => setForm({ ...form, question: e.target.value })} /></label>
      <label>Order<input type="number" min={0} step={1} required value={form.sortOrder}
        onChange={(e) => setForm({ ...form, sortOrder: e.target.value })} /></label>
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
