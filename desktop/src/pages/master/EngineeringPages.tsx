import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { api, PROCESS_KINDS, type Material, type Process, type ProcessKind } from '../../api/client';
import { usePermissions } from '../../auth/PermissionsContext';
import { UploadLink } from './ExcelUploadPage';
import { errorText, inr } from '../inventory/format';

const MATERIAL_PAGE = 'materials';
const PROCESS_PAGE = 'processes';

/**
 * Master › Engineering › Materials: the grades items are made of (picked on the item form), with their standard and density.
 * Codes are stored upper-case; a material on items can't be deleted (make it inactive instead).
 */
export function MaterialsPage() {
  const { can } = usePermissions();
  const [rows, setRows] = useState<Material[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [editing, setEditing] = useState<Material | 'new' | null>(null);

  const load = useCallback(async () => {
    try { setRows(await api.materials()); setError(null); } catch (e) { setError(errorText(e)); }
  }, []);
  useEffect(() => { void load(); }, [load]);

  async function remove(m: Material) {
    if (!confirm(`Delete material ${m.code}?`)) return;
    try { await api.deleteMaterial(m.id); await load(); } catch (e) { setError(errorText(e)); }
  }

  return (
    <>
      <div className="page-head">
        <h1>Materials</h1>
        <div className="row-actions">
          <UploadLink kind="materials" page="materials" />
          {can(MATERIAL_PAGE, 'write') && editing === null && <button onClick={() => setEditing('new')}>Add material</button>}
        </div>
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      {editing !== null && (
        <MaterialForm material={editing === 'new' ? null : editing} onDone={async (saved) => { setEditing(null); if (saved) await load(); }} />
      )}
      <div className="card table-wrap">
        <table aria-label="Materials">
          <thead><tr><th>Grade</th><th>Name</th><th>Standard</th><th className="num">Density (g/cm³)</th><th className="num">Items</th><th>Status</th><th /></tr></thead>
          <tbody>
            {rows?.map((m) => (
              <tr key={m.id}>
                <td><code>{m.code}</code></td><td>{m.name}</td><td>{m.specification ?? '—'}</td>
                <td className="num">{m.density ?? '—'}</td><td className="num">{m.itemCount}</td>
                <td>{m.isActive ? 'Active' : <span className="badge">Inactive</span>}</td>
                <td className="row-actions">
                  {can(MATERIAL_PAGE, 'update') && <button className="link" onClick={() => setEditing(m)}>Edit</button>}
                  {can(MATERIAL_PAGE, 'delete') && m.itemCount === 0 && <button className="link danger" onClick={() => remove(m)}>Delete</button>}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
        {rows && rows.length === 0 && <p className="hint">No materials yet. Common grades: EN8, EN19, MS (IS 2062), SS304, Al 6061.</p>}
      </div>
    </>
  );
}

function MaterialForm({ material, onDone }: { material: Material | null; onDone: (saved: boolean) => Promise<void> }) {
  const [form, setForm] = useState({
    code: material?.code ?? '', name: material?.name ?? '', specification: material?.specification ?? '',
    density: material?.density == null ? '' : String(material.density), isActive: material?.isActive ?? true,
  });
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    try {
      await api.saveMaterial({
        code: form.code.trim().toUpperCase(), name: form.name.trim(), specification: form.specification.trim() || null,
        density: form.density === '' ? null : Number(form.density), isActive: form.isActive,
      }, material?.id);
      await onDone(true);
    } catch (err) { setError(errorText(err)); setBusy(false); }
  }
  return (
    <form className="card form-grid" onSubmit={submit} aria-label={material ? 'Edit material' : 'Add material'}>
      <h2>{material ? `Edit ${material.code}` : 'Add material'}</h2>
      <label>Grade<input required maxLength={30} value={form.code} onChange={(e) => setForm({ ...form, code: e.target.value })} /></label>
      <label>Name<input required maxLength={100} value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} /></label>
      <label>Standard<input maxLength={100} placeholder="IS 1570" value={form.specification}
        onChange={(e) => setForm({ ...form, specification: e.target.value })} /></label>
      <label>Density (g/cm³)<input type="number" min={0.0001} max={100} step="0.0001" value={form.density}
        onChange={(e) => setForm({ ...form, density: e.target.value })} /></label>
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
 * Master › Engineering › Processes: operations parts go through, done in-house or by a subcontractor, with the hourly rate
 * bills of materials use for costing their routing.
 */
export function ProcessesPage() {
  const { can } = usePermissions();
  const [rows, setRows] = useState<Process[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [editing, setEditing] = useState<Process | 'new' | null>(null);

  const load = useCallback(async () => {
    try { setRows(await api.processes()); setError(null); } catch (e) { setError(errorText(e)); }
  }, []);
  useEffect(() => { void load(); }, [load]);

  async function remove(p: Process) {
    if (!confirm(`Delete process ${p.code}?`)) return;
    try { await api.deleteProcess(p.id); await load(); } catch (e) { setError(errorText(e)); }
  }

  return (
    <>
      <div className="page-head">
        <h1>Processes</h1>
        <div className="row-actions">
          <UploadLink kind="processes" page="processes" />
          {can(PROCESS_PAGE, 'write') && editing === null && <button onClick={() => setEditing('new')}>Add process</button>}
        </div>
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      {editing !== null && (
        <ProcessForm process={editing === 'new' ? null : editing} onDone={async (saved) => { setEditing(null); if (saved) await load(); }} />
      )}
      <div className="card table-wrap">
        <table aria-label="Processes">
          <thead><tr><th>Code</th><th>Name</th><th>Done</th><th className="num">Rate / hour</th><th>Description</th><th className="num">BOMs</th><th>Status</th><th /></tr></thead>
          <tbody>
            {rows?.map((p) => (
              <tr key={p.id}>
                <td><code>{p.code}</code></td><td>{p.name}</td><td>{p.kind}</td>
                <td className="num">{inr.format(p.hourlyRate)}</td><td>{p.description ?? '—'}</td><td className="num">{p.bomCount}</td>
                <td>{p.isActive ? 'Active' : <span className="badge">Inactive</span>}</td>
                <td className="row-actions">
                  {can(PROCESS_PAGE, 'update') && <button className="link" onClick={() => setEditing(p)}>Edit</button>}
                  {can(PROCESS_PAGE, 'delete') && p.bomCount === 0 && <button className="link danger" onClick={() => remove(p)}>Delete</button>}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
        {rows && rows.length === 0 && <p className="hint">No processes yet. Examples: TURN (CNC turning), MILL, DRILL, GRIND, HT (heat treatment, subcontract).</p>}
      </div>
    </>
  );
}

function ProcessForm({ process, onDone }: { process: Process | null; onDone: (saved: boolean) => Promise<void> }) {
  const [form, setForm] = useState({
    code: process?.code ?? '', name: process?.name ?? '', kind: (process?.kind ?? 'In-house') as ProcessKind,
    hourlyRate: String(process?.hourlyRate ?? 0), description: process?.description ?? '', isActive: process?.isActive ?? true,
  });
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    try {
      await api.saveProcess({
        code: form.code.trim().toUpperCase(), name: form.name.trim(), kind: form.kind, hourlyRate: Number(form.hourlyRate) || 0,
        description: form.description.trim() || null, isActive: form.isActive,
      }, process?.id);
      await onDone(true);
    } catch (err) { setError(errorText(err)); setBusy(false); }
  }
  return (
    <form className="card form-grid" onSubmit={submit} aria-label={process ? 'Edit process' : 'Add process'}>
      <h2>{process ? `Edit ${process.code}` : 'Add process'}</h2>
      <label>Code<input required maxLength={20} value={form.code} onChange={(e) => setForm({ ...form, code: e.target.value })} /></label>
      <label>Name<input required maxLength={100} value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} /></label>
      <label>Done
        <select aria-label="Done" value={form.kind} onChange={(e) => setForm({ ...form, kind: e.target.value as ProcessKind })}>
          {PROCESS_KINDS.map((k) => <option key={k}>{k}</option>)}
        </select>
      </label>
      <label>Rate / hour (₹)<input type="number" min={0} step="0.01" value={form.hourlyRate}
        onChange={(e) => setForm({ ...form, hourlyRate: e.target.value })} /></label>
      <label className="span-all">Description<input maxLength={300} value={form.description}
        onChange={(e) => setForm({ ...form, description: e.target.value })} /></label>
      <label className="check-label"><input type="checkbox" checked={form.isActive} onChange={(e) => setForm({ ...form, isActive: e.target.checked })} /> Active</label>
      <div className="actions">
        <button disabled={busy}>{busy ? 'Saving…' : 'Save'}</button>
        <button type="button" className="link" onClick={() => onDone(false)}>Cancel</button>
        {error && <span role="alert" className="error">{error}</span>}
      </div>
    </form>
  );
}
