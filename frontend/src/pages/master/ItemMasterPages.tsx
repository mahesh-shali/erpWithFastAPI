import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { api, type HsnCode, type HsnKind, type ItemCategory } from '../../api/client';
import { usePermissions } from '../../auth/PermissionsContext';
import { UploadLink } from './ExcelUploadPage';
import { useDebounced } from '../DataPages';
import { errorText } from '../inventory/format';

const CATEGORY_PAGE = 'categories';
const HSN_PAGE = 'hsn-codes';

/**
 * Master › Inventory › Categories. Items keep the category name, so renaming one renames it on its items; a category with
 * items can't be deleted (make it inactive: it stays on those items but can't be given to new ones). A name typed on an
 * item that isn't here yet is added automatically.
 */
export function CategoriesPage() {
  const { can } = usePermissions();
  const [rows, setRows] = useState<ItemCategory[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [editing, setEditing] = useState<ItemCategory | 'new' | null>(null);

  const load = useCallback(async () => {
    try { setRows(await api.itemCategories()); setError(null); } catch (e) { setError(errorText(e)); }
  }, []);
  useEffect(() => { void load(); }, [load]);

  async function remove(c: ItemCategory) {
    if (!confirm(`Delete category ${c.name}?`)) return;
    try { await api.deleteItemCategory(c.id); await load(); } catch (e) { setError(errorText(e)); }
  }

  return (
    <>
      <div className="page-head">
        <h1>Categories</h1>
        {can(CATEGORY_PAGE, 'write') && editing === null && <button onClick={() => setEditing('new')}>Add category</button>}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      {editing !== null && (
        <CategoryForm category={editing === 'new' ? null : editing} onDone={async (saved) => { setEditing(null); if (saved) await load(); }} />
      )}
      <div className="card table-wrap">
        <table aria-label="Categories">
          <thead><tr><th>Name</th><th>Description</th><th className="num">Items</th><th>Status</th><th /></tr></thead>
          <tbody>
            {rows?.map((c) => (
              <tr key={c.id}>
                <td>{c.name}</td><td>{c.description ?? '—'}</td><td className="num">{c.itemCount}</td>
                <td>{c.isActive ? 'Active' : <span className="badge">Inactive</span>}</td>
                <td className="row-actions">
                  {can(CATEGORY_PAGE, 'update') && <button className="link" onClick={() => setEditing(c)}>Edit</button>}
                  {can(CATEGORY_PAGE, 'delete') && c.itemCount === 0 && <button className="link danger" onClick={() => remove(c)}>Delete</button>}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
        {rows && rows.length === 0 && <p className="hint">No categories yet. Add some (Castings, Fasteners, Consumables…) or type one on an item.</p>}
      </div>
    </>
  );
}

function CategoryForm({ category, onDone }: { category: ItemCategory | null; onDone: (saved: boolean) => Promise<void> }) {
  const [form, setForm] = useState({ name: category?.name ?? '', description: category?.description ?? '', isActive: category?.isActive ?? true });
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const renaming = category !== null && category.itemCount > 0 && form.name.trim() !== category.name;
  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    try {
      await api.saveItemCategory({ name: form.name.trim(), description: form.description.trim() || null, isActive: form.isActive }, category?.id);
      await onDone(true);
    } catch (err) { setError(errorText(err)); setBusy(false); }
  }
  return (
    <form className="card form-grid" onSubmit={submit} aria-label={category ? 'Edit category' : 'Add category'}>
      <h2>{category ? `Edit ${category.name}` : 'Add category'}</h2>
      <label>Name<input required maxLength={100} value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} /></label>
      <label>Description<input maxLength={300} value={form.description} onChange={(e) => setForm({ ...form, description: e.target.value })} /></label>
      <label className="check-label"><input type="checkbox" checked={form.isActive} onChange={(e) => setForm({ ...form, isActive: e.target.checked })} /> Active</label>
      {renaming && <p className="hint span-all">The new name is written to its {category.itemCount} item(s).</p>}
      <div className="actions">
        <button disabled={busy}>{busy ? 'Saving…' : 'Save'}</button>
        <button type="button" className="link" onClick={() => onDone(false)}>Cancel</button>
        {error && <span role="alert" className="error">{error}</span>}
      </div>
    </form>
  );
}

/**
 * Master › Inventory › HSN / SAC codes and their GST rate. Picking a code on an item fills its GST %; a changed rate here can
 * be applied to the items that carry the code. Codes starting 99 are SAC (services).
 */
export function HsnCodesPage() {
  const { can } = usePermissions();
  const [rows, setRows] = useState<HsnCode[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [editing, setEditing] = useState<HsnCode | 'new' | null>(null);
  const [search, setSearch] = useState('');
  const term = useDebounced(search.trim());

  const load = useCallback(async () => {
    try { setRows(await api.hsnCodes(false, term)); setError(null); } catch (e) { setError(errorText(e)); }
  }, [term]);
  useEffect(() => { void load(); }, [load]);

  async function remove(h: HsnCode) {
    if (!confirm(`Delete code ${h.code}?`)) return;
    try { await api.deleteHsnCode(h.id); await load(); } catch (e) { setError(errorText(e)); }
  }

  return (
    <>
      <div className="page-head">
        <h1>HSN / SAC codes</h1>
        <div className="row-actions">
          <UploadLink kind="hsn-codes" page="hsn-codes" />
          {can(HSN_PAGE, 'write') && editing === null && <button onClick={() => setEditing('new')}>Add code</button>}
        </div>
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      {editing !== null && (
        <HsnForm hsn={editing === 'new' ? null : editing} onDone={async (saved) => { setEditing(null); if (saved) await load(); }} />
      )}
      <div className="card toolbar">
        <label className="grow">Search<input type="search" placeholder="Code or description" value={search}
          onChange={(e) => setSearch(e.target.value)} /></label>
      </div>
      <div className="card table-wrap">
        <table aria-label="HSN / SAC codes">
          <thead><tr><th>Code</th><th>Kind</th><th>Description</th><th className="num">GST %</th><th className="num">Items</th><th>Status</th><th /></tr></thead>
          <tbody>
            {rows?.map((h) => (
              <tr key={h.id}>
                <td><code>{h.code}</code></td><td>{h.kind}</td><td>{h.description ?? '—'}</td>
                <td className="num">{h.taxRate}</td><td className="num">{h.itemCount}</td>
                <td>{h.isActive ? 'Active' : <span className="badge">Inactive</span>}</td>
                <td className="row-actions">
                  {can(HSN_PAGE, 'update') && <button className="link" onClick={() => setEditing(h)}>Edit</button>}
                  {can(HSN_PAGE, 'delete') && h.itemCount === 0 && <button className="link danger" onClick={() => remove(h)}>Delete</button>}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
        {rows && rows.length === 0 && <p className="hint">{term ? 'No codes match.' : 'No codes yet. Codes typed on items are added here.'}</p>}
      </div>
    </>
  );
}

function HsnForm({ hsn, onDone }: { hsn: HsnCode | null; onDone: (saved: boolean) => Promise<void> }) {
  const [form, setForm] = useState({
    code: hsn?.code ?? '', kind: (hsn?.kind ?? '') as HsnKind | '', description: hsn?.description ?? '',
    taxRate: String(hsn?.taxRate ?? 18), isActive: hsn?.isActive ?? true, applyToItems: false,
  });
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const rateChanged = hsn !== null && hsn.itemCount > 0 && Number(form.taxRate) !== hsn.taxRate;
  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    try {
      await api.saveHsnCode({
        code: form.code.trim(), kind: form.kind || null, description: form.description.trim() || null, taxRate: Number(form.taxRate) || 0,
        isActive: form.isActive, applyToItems: rateChanged && form.applyToItems,
      }, hsn?.id);
      await onDone(true);
    } catch (err) { setError(errorText(err)); setBusy(false); }
  }
  return (
    <form className="card form-grid" onSubmit={submit} aria-label={hsn ? 'Edit code' : 'Add code'}>
      <h2>{hsn ? `Edit ${hsn.code}` : 'Add HSN / SAC code'}</h2>
      <label>Code<input required pattern="[0-9]{4,8}" title="4 to 8 digits" inputMode="numeric" maxLength={8} value={form.code}
        onChange={(e) => setForm({ ...form, code: e.target.value })} /></label>
      <label>Kind
        <select aria-label="Kind" value={form.kind} onChange={(e) => setForm({ ...form, kind: e.target.value as HsnKind | '' })}>
          <option value="">From the code</option><option value="HSN">HSN (goods)</option><option value="SAC">SAC (services)</option>
        </select>
      </label>
      <label>GST %<input required type="number" min={0} max={100} step="0.01" value={form.taxRate}
        onChange={(e) => setForm({ ...form, taxRate: e.target.value })} /></label>
      <label className="span-all">Description<input maxLength={300} value={form.description}
        onChange={(e) => setForm({ ...form, description: e.target.value })} /></label>
      <label className="check-label"><input type="checkbox" checked={form.isActive} onChange={(e) => setForm({ ...form, isActive: e.target.checked })} /> Active</label>
      {rateChanged && (
        <label className="check-label span-all"><input type="checkbox" checked={form.applyToItems}
          onChange={(e) => setForm({ ...form, applyToItems: e.target.checked })} /> Apply the new GST % to its {hsn.itemCount} item(s)</label>
      )}
      {hsn && hsn.itemCount > 0 && form.code.trim() !== hsn.code && <p className="hint span-all">The new code is written to its {hsn.itemCount} item(s).</p>}
      <div className="actions">
        <button disabled={busy}>{busy ? 'Saving…' : 'Save'}</button>
        <button type="button" className="link" onClick={() => onDone(false)}>Cancel</button>
        {error && <span role="alert" className="error">{error}</span>}
      </div>
    </form>
  );
}
