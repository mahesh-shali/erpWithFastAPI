import { useEffect, useRef, useState, type ChangeEvent } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { api, type UploadKind, type UploadResult } from '../../api/client';
import { usePermissions } from '../../auth/PermissionsContext';
import { saveFile } from '../../components/download';
import { errorText, num } from '../inventory/format';

/** Same limit as the API (UploadWorkbook.MaxFileBytes). */
export const MAX_UPLOAD_BYTES = 3 * 1024 * 1024;
const UPLOAD_PAGE = 'master-upload';
const ROUTE = '/master/excel-upload';

/** "Upload from Excel" on a master's own screen, for those who may use it. */
export function UploadLink({ kind, page }: { kind: string; page: string }) {
  const { can } = usePermissions();
  if (!can(UPLOAD_PAGE, 'write') || !(can(page, 'write') || can(page, 'update'))) return null;
  return <Link to={`${ROUTE}?kind=${kind}`}>Upload from Excel</Link>;
}

const readBase64 = (file: File) => new Promise<string>((resolve, reject) => {
  const reader = new FileReader();
  reader.onload = () => resolve(String(reader.result).split(',')[1] ?? '');
  reader.onerror = () => reject(new Error('The file could not be read. Close it in Excel and choose it again.'));
  reader.readAsDataURL(file);
});
const records = (n: number) => `${num.format(n)} ${n === 1 ? 'record' : 'records'}`;

/** Master › General › Excel Upload: download a sheet, fill it in, choose it (which only checks it), then import it. */
export function ExcelUploadPage() {
  const { can } = usePermissions();
  const [params, setParams] = useSearchParams();
  const [kinds, setKinds] = useState<UploadKind[] | null>(null);
  const [file, setFile] = useState<{ name: string; content: string } | null>(null);
  const [update, setUpdate] = useState(false);
  const [result, setResult] = useState<UploadResult | null>(null);
  const [busy, setBusy] = useState<'file' | 'check' | 'import' | null>(null);
  const [error, setError] = useState<string | null>(null);
  const turn = useRef(0); // an answer for a file or a master that is no longer chosen is dropped

  useEffect(() => {
    let alive = true;
    api.uploadKinds().then((k) => alive && setKinds(k)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, []);
  const kind = kinds?.find((k) => k.key === params.get('kind')) ?? kinds?.[0];
  const updating = update && !!kind?.canUpdate;

  function reset() {
    turn.current++;
    setFile(null); setResult(null); setError(null); setBusy(null);
  }

  async function download(data: boolean) {
    if (!kind) return;
    setBusy('file'); setError(null);
    try { saveFile(await api.uploadTemplate(kind.key, data)); } catch (e) { setError(errorText(e)); } finally { setBusy(null); }
  }

  async function send(f: { name: string; content: string }, updateExisting: boolean, save: boolean) {
    if (!kind) return;
    const mine = ++turn.current;
    setBusy(save ? 'import' : 'check'); setError(null);
    if (!save) setResult(null);
    try {
      const r = await api.uploadMaster(kind.key, { fileName: f.name, content: f.content, updateExisting, import: save });
      if (mine !== turn.current) return;
      setResult(r);
      if (r.imported) setFile(null); // so it can't be sent twice
    } catch (e) {
      if (mine === turn.current) setError(errorText(e));
    } finally {
      if (mine === turn.current) setBusy(null);
    }
  }

  async function choose(e: ChangeEvent<HTMLInputElement>) {
    const chosen = e.target.files?.[0];
    reset();
    if (!chosen) return;
    if (!/\.xlsx$/i.test(chosen.name)) return setError('Choose an Excel Workbook (.xlsx). In Excel: File › Save As › Excel Workbook.');
    if (chosen.size > MAX_UPLOAD_BYTES) return setError('The file is larger than 3 MB. Split it into several files.');
    const mine = turn.current;
    try {
      const f = { name: chosen.name, content: await readBase64(chosen) };
      if (mine !== turn.current) return;
      setFile(f);
      await send(f, updating, false);
    } catch (err) { setError(errorText(err)); }
  }

  if (!kinds) return <><h1>Excel upload</h1>{error ? <p role="alert" className="error">{error}</p> : <p className="hint">Loading…</p>}</>;
  if (!kind) return <><h1>Excel upload</h1><p className="card">You may not add or change any of the masters that can be uploaded.</p></>;

  const toSave = result ? result.added + result.changed : 0;
  return (
    <>
      <h1>Excel upload</h1>
      <section className="card" aria-label="Get the file">
        <h2>1. Get the sheet and fill it in</h2>
        <div className="toolbar">
          <label>Master
            <select aria-label="Master" value={kind.key} disabled={busy === 'import'}
              onChange={(e) => { reset(); setUpdate(false); setParams({ kind: e.target.value }, { replace: true }); }}>
              {kinds.map((k) => <option key={k.key} value={k.key}>{k.name}</option>)}
            </select>
          </label>
          <button type="button" disabled={busy !== null} onClick={() => void download(false)}>Download empty sheet</button>
          {kind.canRead && kind.canUpdate && <button type="button" disabled={busy !== null} onClick={() => void download(true)}>Download with current data</button>}
        </div>
        <details className="upload-columns">
          <summary>{kind.columns.length} columns in {kind.name}</summary>
          <div className="table-wrap">
            <table aria-label="Columns">
              <thead><tr><th>Column</th><th>What to fill in</th></tr></thead>
              <tbody>
                {kind.columns.map((c) => (
                  <tr key={c.header}>
                    <td>{c.header}{c.required && <span className="tag">needed</span>}</td>
                    <td>{[c.options.length > 0 ? `${c.options.join(', ')}.` : '', c.note ?? ''].filter(Boolean).join(' ') || '—'}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </details>
      </section>

      {can(UPLOAD_PAGE, 'write') && (
        <section className="card" aria-label="Choose the file">
          <h2>2. Choose the filled file</h2>
          <div className="toolbar">
            <label>Excel file (.xlsx)
              {/* Cleared on click, so the same file can be chosen again after correcting it. */}
              <input type="file" accept=".xlsx" aria-label="Excel file" disabled={busy === 'import'}
                onClick={(e) => { e.currentTarget.value = ''; }} onChange={(e) => void choose(e)} />
            </label>
            {kind.canUpdate && (
              <label className="check-label">
                <input type="checkbox" checked={update} disabled={busy === 'import'}
                  onChange={(e) => { setUpdate(e.target.checked); setResult(null); if (file) void send(file, e.target.checked, false); }} />
                Change records that are already there
              </label>
            )}
          </div>
          <p className="hint">
            The file is only checked first; nothing is saved until you import it. Records are found by {kind.match}.{' '}
            {updating ? 'Cells left blank stay as they are.' : 'Records that are already there are left as they are.'}
          </p>
        </section>
      )}
      {error && <p role="alert" className="error">{error}</p>}
      {busy === 'check' && <p className="hint" role="status">Checking the file…</p>}

      {result?.imported && (
        <p role="status" className="ok">
          Saved: {num.format(result.added)} added, {num.format(result.changed)} changed. <Link to={kind.route}>Open {kind.name}</Link>
        </p>
      )}
      {result && !result.imported && (
        <section className="card" aria-label="Result of the check">
          <h2>3. {result.errors > 0 ? 'Correct the file' : toSave > 0 ? 'Import' : 'Nothing to import'}</h2>
          <p>
            {file?.name}: {num.format(result.rows)} {result.rows === 1 ? 'row' : 'rows'}. {num.format(result.added)} to add, {num.format(result.changed)} to change
            {result.same > 0 && `, ${num.format(result.same)} without a change`}{result.skipped > 0 && `, ${num.format(result.skipped)} already there and left out`}.
          </p>
          {result.ignoredColumns.length > 0 && <p className="hint">Columns that aren't used: {result.ignoredColumns.join(', ')}.</p>}
          {result.errors > 0
            ? <p className="error">{num.format(result.errors)} {result.errors === 1 ? 'error' : 'errors'}: nothing can be saved yet. Correct the file, save it in Excel and choose it again.</p>
            : toSave > 0 && <button type="button" disabled={busy !== null} onClick={() => file && void send(file, updating, true)}>{busy === 'import' ? 'Importing…' : `Import ${records(toSave)}`}</button>}
        </section>
      )}
      {result && result.problems.length > 0 && (
        <section className="card">
          <h2>{result.errors > 0 ? 'Errors and warnings' : 'Warnings'}</h2>
          <div className="table-wrap">
            <table aria-label="Problems">
              <thead><tr><th>Row</th><th>Column</th><th /><th>Message</th></tr></thead>
              <tbody>
                {result.problems.map((p, i) => (
                  <tr key={i}>
                    <td>{p.row}</td><td>{p.column ?? '—'}</td>
                    <td><span className={`tag ${p.severity === 'Error' ? 'danger' : 'warn'}`}>{p.severity}</span></td><td>{p.message}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          {result.errors + result.warnings > result.problems.length && <p className="hint">The first {result.problems.length} of {num.format(result.errors + result.warnings)}.</p>}
        </section>
      )}
      {result && !result.imported && result.preview.length > 0 && (
        <section className="card">
          <h2>What the file does</h2>
          <div className="table-wrap">
            <table aria-label="Preview">
              <thead><tr><th>Row</th><th>{kind.match}</th><th>Name</th><th>Action</th></tr></thead>
              <tbody>
                {result.preview.map((p) => (
                  <tr key={p.row}><td>{p.row}</td><td>{p.key}</td><td>{p.name ?? '—'}</td><td>{p.action === 'Add' ? 'New' : p.changes.join('; ')}</td></tr>
                ))}
              </tbody>
            </table>
          </div>
          {toSave > result.preview.length && <p className="hint">The first {result.preview.length} of {num.format(toSave)}.</p>}
        </section>
      )}
    </>
  );
}
