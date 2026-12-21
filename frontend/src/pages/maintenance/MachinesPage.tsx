import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { api, type Machine, type Process } from '../../api/client';
import { usePermissions } from '../../auth/PermissionsContext';
import { UploadLink } from '../master/ExcelUploadPage';
import { errorText, fmtDate } from '../inventory/format';

const PAGE = 'machines';

/** Maintenance › Machines › Machine Register: the shop floor's machines and the process each one does. */
export function MachinesPage() {
  const { can } = usePermissions();
  const [rows, setRows] = useState<Machine[] | null>(null);
  const [processes, setProcesses] = useState<Process[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [editing, setEditing] = useState<Machine | 'new' | null>(null);

  const load = useCallback(async () => {
    try { setRows(await api.machines()); setError(null); } catch (e) { setError(errorText(e)); }
  }, []);
  useEffect(() => { void load(); }, [load]);
  useEffect(() => {
    let alive = true;
    api.processes(true).then((p) => alive && setProcesses(p)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, []);

  async function remove(m: Machine) {
    if (!confirm(`Delete machine ${m.code}?`)) return;
    try { await api.deleteMachine(m.id); await load(); } catch (e) { setError(errorText(e)); }
  }

  return (
    <>
      <div className="page-head">
        <h1>Machine register</h1>
        <div className="row-actions">
          <UploadLink kind="machines" page="machines" />
          {can(PAGE, 'write') && editing === null && <button onClick={() => setEditing('new')}>Add machine</button>}
        </div>
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      {editing !== null && (
        <MachineForm key={editing === 'new' ? 'new' : editing.id} machine={editing === 'new' ? null : editing} processes={processes}
          onDone={async (saved) => { setEditing(null); if (saved) await load(); }} />
      )}
      <div className="card table-wrap">
        <table aria-label="Machines">
          <thead><tr><th>Machine no.</th><th>Name</th><th>Process</th><th>Make / model</th><th>Serial no.</th><th>Capacity</th><th>Location</th>
            <th>Installed</th><th>Status</th><th /></tr></thead>
          <tbody>
            {rows?.map((m) => (
              <tr key={m.id}>
                <td><code>{m.code}</code></td><td title={m.remarks ?? undefined}>{m.name}</td><td>{m.process ?? '—'}</td>
                <td>{[m.make, m.model].filter(Boolean).join(' ') || '—'}</td><td>{m.serialNo ?? '—'}</td><td>{m.capacity ?? '—'}</td>
                <td>{m.location ?? '—'}</td><td>{m.installedOn ? fmtDate(m.installedOn) : '—'}</td>
                <td>{m.isActive ? 'Active' : <span className="badge">Inactive</span>}</td>
                <td className="row-actions">
                  {can(PAGE, 'update') && <button className="link" onClick={() => setEditing(m)}>Edit</button>}
                  {can(PAGE, 'delete') && <button className="link danger" onClick={() => remove(m)}>Delete</button>}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
        {rows && rows.length === 0 && <p className="hint">No machines yet. Add each one with the number painted on it, e.g. CNC-01.</p>}
      </div>
    </>
  );
}

type TextField = 'code' | 'name' | 'make' | 'model' | 'serialNo' | 'capacity' | 'location' | 'installedOn' | 'remarks';

function MachineForm({ machine, processes, onDone }: { machine: Machine | null; processes: Process[]; onDone: (saved: boolean) => Promise<void> }) {
  const [form, setForm] = useState({
    code: machine?.code ?? '', name: machine?.name ?? '', processId: machine?.processId ?? '', make: machine?.make ?? '',
    model: machine?.model ?? '', serialNo: machine?.serialNo ?? '', capacity: machine?.capacity ?? '', location: machine?.location ?? '',
    installedOn: machine?.installedOn ?? '', remarks: machine?.remarks ?? '', isActive: machine?.isActive ?? true,
  });
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const set = (k: TextField) => (e: { target: { value: string } }) => setForm({ ...form, [k]: e.target.value });
  const blank = (s: string) => s.trim() || null;

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    try {
      await api.saveMachine({
        code: form.code.trim().toUpperCase(), name: form.name.trim(), processId: form.processId || null, make: blank(form.make),
        model: blank(form.model), serialNo: blank(form.serialNo), capacity: blank(form.capacity), location: blank(form.location),
        installedOn: form.installedOn || null, remarks: blank(form.remarks), isActive: form.isActive,
      }, machine?.id);
      await onDone(true);
    } catch (err) { setError(errorText(err)); setBusy(false); }
  }

  return (
    <form className="card form-grid" onSubmit={submit} aria-label={machine ? 'Edit machine' : 'Add machine'}>
      <h2>{machine ? `Edit ${machine.code}` : 'Add machine'}</h2>
      <label>Machine no.<input required maxLength={30} value={form.code} onChange={set('code')} /></label>
      <label>Name<input required maxLength={100} value={form.name} onChange={set('name')} /></label>
      <label>Process
        <select aria-label="Process" value={form.processId} onChange={(e) => setForm({ ...form, processId: e.target.value })}>
          <option value="">None</option>
          {/* The machine keeps a process that was made inactive later. */}
          {machine?.processId && !processes.some((p) => p.id === machine.processId) && <option value={machine.processId}>{machine.process} · inactive</option>}
          {processes.map((p) => <option key={p.id} value={p.id}>{p.code} · {p.name}</option>)}
        </select>
      </label>
      <label>Make<input maxLength={100} value={form.make} onChange={set('make')} /></label>
      <label>Model<input maxLength={100} value={form.model} onChange={set('model')} /></label>
      <label>Serial no.<input maxLength={100} value={form.serialNo} onChange={set('serialNo')} /></label>
      <label>Capacity<input maxLength={100} placeholder="Ø250 × 500 mm" value={form.capacity} onChange={set('capacity')} /></label>
      <label>Location<input maxLength={100} placeholder="Bay 1" value={form.location} onChange={set('location')} /></label>
      <label>Installed on<input type="date" value={form.installedOn} onChange={set('installedOn')} /></label>
      <label className="span-all">Remarks<input maxLength={500} value={form.remarks} onChange={set('remarks')} /></label>
      <label className="check-label"><input type="checkbox" checked={form.isActive} onChange={(e) => setForm({ ...form, isActive: e.target.checked })} /> Active</label>
      <div className="actions">
        <button disabled={busy}>{busy ? 'Saving…' : 'Save'}</button>
        <button type="button" className="link" onClick={() => onDone(false)}>Cancel</button>
        {error && <span role="alert" className="error">{error}</span>}
      </div>
    </form>
  );
}
