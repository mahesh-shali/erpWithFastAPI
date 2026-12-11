import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { api, type ChecklistAnswer, type ChecklistAnswerInput, type ChecklistAnswerValue, type ChecklistKind } from '../../api/client';
import { errorText } from '../inventory/format';

export const CHECKLIST_ROUTE = '/master/checklists';

interface Row { questionId: string | null; question: string; answer: ChecklistAnswerValue | ''; remarks: string }

/**
 * A checklist recorded on a document (feasibility study on an enquiry; contract review and risk analysis on a customer P.O.):
 * the saved answers, or, when editing, the active questions of the master (Master › General › Checklists) to answer, plus
 * the document's own result and remarks. A No needs a remark (checked by the API too).
 */
export function ChecklistEditor({
  kind, title, answers, editable, results, result, remarks, busy, submitLabel, onSubmit, remarksFor = [],
}: {
  kind: ChecklistKind; title: string; answers: ChecklistAnswer[]; editable: boolean; results: string[]; result: string | null;
  remarks: string | null; busy: boolean; submitLabel: string;
  /** Results that need remarks (e.g. Not Feasible: why; High risk: how it is handled). */
  remarksFor?: string[];
  onSubmit: (result: string, remarks: string | null, answers: ChecklistAnswerInput[]) => void;
}) {
  const [rows, setRows] = useState<Row[]>([]);
  const [choice, setChoice] = useState(result && results.includes(result) ? result : '');
  const [note, setNote] = useState(remarks ?? '');
  const [error, setError] = useState<string | null>(null);

  const resultKey = results.join('|');
  // Re-sync when the saved document changes (not on every render: callers may pass a new results array each time).
  useEffect(() => { setChoice(result && resultKey.split('|').includes(result) ? result : ''); setNote(remarks ?? ''); }, [result, remarks, resultKey]);
  useEffect(() => {
    const saved: Row[] = answers.map((a) => ({ questionId: a.questionId, question: a.question, answer: a.answer, remarks: a.remarks ?? '' }));
    if (!editable || saved.length > 0) { setRows(saved); return; }
    let alive = true;
    api.checklists(kind, true)
      .then((qs) => alive && setRows(qs.map((q) => ({ questionId: q.id, question: q.question, answer: '', remarks: '' }))))
      .catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [kind, answers, editable]);

  const setRow = (i: number, patch: Partial<Row>) => setRows(rows.map((r, j) => (j === i ? { ...r, ...patch } : r)));
  const complete = rows.length > 0 && rows.every((r) => r.answer && (r.answer !== 'No' || r.remarks.trim()));
  const needsNote = remarksFor.includes(choice);

  return (
    <section className="card" aria-label={title}>
      <h2>{title}</h2>
      {error && <p role="alert" className="error">{error}</p>}
      {rows.length === 0 && (editable
        ? <p className="hint">No {kind.toLowerCase()} questions yet. Add them in <Link to={CHECKLIST_ROUTE}>Master › General › Checklists</Link>.</p>
        : <p className="hint">Not recorded yet.</p>)}
      {rows.length > 0 && (
        <div className="table-wrap">
          <table aria-label={`${title} questions`} className="lines">
            <thead><tr><th>#</th><th>Question</th><th>Answer</th><th>Remarks</th></tr></thead>
            <tbody>
              {rows.map((r, i) => (
                <tr key={i}>
                  <td>{i + 1}</td><td>{r.question}</td>
                  <td>{editable ? (
                    <select aria-label={`Answer ${i + 1}`} value={r.answer} onChange={(e) => setRow(i, { answer: e.target.value as ChecklistAnswerValue })}>
                      <option value="">—</option><option>Yes</option><option>No</option><option>N/A</option>
                    </select>
                  ) : r.answer}</td>
                  <td>{editable
                    ? <input aria-label={`Remarks ${i + 1}`} maxLength={300} required={r.answer === 'No'} value={r.remarks}
                        onChange={(e) => setRow(i, { remarks: e.target.value })} />
                    : r.remarks || '—'}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {editable && rows.length > 0 && (
        <form className="form-grid" aria-label={`Record ${title.toLowerCase()}`} onSubmit={(e) => {
          e.preventDefault();
          onSubmit(choice, note.trim() || null, rows.map((r) => ({
            questionId: r.questionId, question: r.question, answer: r.answer as ChecklistAnswerValue, remarks: r.remarks.trim() || null,
          })));
        }}>
          <fieldset className="span-all radio-row">
            <legend>Result</legend>
            {results.map((v) => (
              <label key={v} className="check-label"><input type="radio" name={`${kind}-result`} value={v} checked={choice === v}
                onChange={() => setChoice(v)} /> {v}</label>
            ))}
          </fieldset>
          <label className="span-all">Remarks<input maxLength={1000} required={needsNote} value={note} onChange={(e) => setNote(e.target.value)}
            placeholder={needsNote ? `Needed for ${choice}` : undefined} /></label>
          <div className="actions">
            <button disabled={busy || !choice || !complete || (needsNote && !note.trim())}>{submitLabel}</button>
            {!complete && <span className="hint">Answer every question; a No needs a remark.</span>}
          </div>
        </form>
      )}
    </section>
  );
}
