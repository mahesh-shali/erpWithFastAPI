import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { api, type Lead, type LeadSummary, type PagedResult, type UpsertLead } from '../../api/client';
import { IndianStateList, STATE_LIST_ID } from '../../components/IndianStates';
import { usePermissions } from '../../auth/PermissionsContext';
import { errorText, fmtDate, today } from '../inventory/format';
import { DocPill, ENQUIRY_ROUTE, LEAD_ROUTE, Pager, useDocAction, useSalesLookups } from './shared';

const PAGE = 'leads';
const SOURCES = ['Website', 'Referral', 'Exhibition', 'Cold call', 'Existing customer', 'Advertisement', 'Other'];

/** Sales & Labour Work › Orders › Leads: prospects, their follow-ups, and conversion to customers. */
export function LeadsPage() {
  const { can } = usePermissions();
  const [f, setF] = useState({ status: '', followUpDue: false, search: '', page: 1 });
  const [search, setSearch] = useState('');
  const [data, setData] = useState<PagedResult<LeadSummary> | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => { const t = setTimeout(() => setF((x) => (x.search === search ? x : { ...x, search, page: 1 })), 300); return () => clearTimeout(t); }, [search]);
  useEffect(() => {
    let alive = true;
    api.leads(f).then((d) => alive && setData(d)).catch((e) => alive && setError(errorText(e)));
    return () => { alive = false; };
  }, [f]);

  return (
    <>
      <div className="page-head">
        <h1>Leads</h1>
        {can(PAGE, 'write') && <Link className="button" to={`${LEAD_ROUTE}/new`}>New lead</Link>}
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      <div className="card toolbar">
        <label>Status
          <select aria-label="Status" value={f.status} onChange={(e) => setF({ ...f, status: e.target.value, page: 1 })}>
            <option value="">All</option><option>New</option><option>Contacted</option><option>Qualified</option>
            <option>Converted</option><option>Lost</option>
          </select>
        </label>
        <label className="check-label"><input type="checkbox" checked={f.followUpDue}
          onChange={(e) => setF({ ...f, followUpDue: e.target.checked, page: 1 })} /> Follow-up due</label>
        <label className="grow">Search<input type="search" placeholder="Lead number, company, contact or phone" value={search}
          onChange={(e) => setSearch(e.target.value)} /></label>
      </div>
      <div className="card table-wrap">
        <table aria-label="Leads">
          <thead>
            <tr><th>Number</th><th>Company</th><th>Contact</th><th>Phone</th><th>Source</th><th>Next follow-up</th><th>Status</th></tr>
          </thead>
          <tbody>
            {data?.items.map((l) => (
              <tr key={l.id}>
                <td><Link to={`${LEAD_ROUTE}/${l.id}`}>{l.number}</Link></td>
                <td>{l.companyName}</td><td>{l.contactName ?? '—'}</td><td>{l.phone ?? '—'}</td><td>{l.source ?? '—'}</td>
                <td>{l.nextFollowUp ? fmtDate(l.nextFollowUp) : '—'}{l.followUpDue && <> <span className="tag">Due</span></>}</td>
                <td><DocPill status={l.status} /></td>
              </tr>
            ))}
          </tbody>
        </table>
        {data && data.items.length === 0 && <p className="hint">No leads found.</p>}
        {data && <Pager page={f.page} total={data.total} pageSize={data.pageSize} onPage={(page) => setF({ ...f, page })} />}
      </div>
    </>
  );
}

const emptyForm = {
  companyName: '', contactName: '', phone: '', email: '', city: '', state: '', source: '', requirement: '', nextFollowUp: '', status: 'New',
};

/** /sales/leads/new and /:id: edit while open; convert to a customer (new or existing) or mark lost. */
export function LeadPage() {
  const { id } = useParams();
  const isNew = !id || id === 'new';
  const navigate = useNavigate();
  const { can } = usePermissions();
  const [lead, setLead] = useState<Lead | null>(null);
  const [form, setForm] = useState(emptyForm);
  const [converting, setConverting] = useState<string | null>(null);   // '' = new customer, else an existing customer's id
  const [losing, setLosing] = useState<string | null>(null);
  const { busy, error, setError, notice, act } = useDocAction();

  const open = isNew || (!!lead && ['New', 'Contacted', 'Qualified'].includes(lead.status));
  const editable = isNew ? can(PAGE, 'write') : open && can(PAGE, 'update');
  const { customers, lookupError } = useSalesLookups({ customers: converting !== null });

  const fill = useCallback((l: Lead) => {
    setLead(l);
    setForm({ companyName: l.companyName, contactName: l.contactName ?? '', phone: l.phone ?? '', email: l.email ?? '', city: l.city ?? '',
      state: l.state ?? '', source: l.source ?? '', requirement: l.requirement ?? '', nextFollowUp: l.nextFollowUp ?? '',
      status: ['New', 'Contacted', 'Qualified'].includes(l.status) ? l.status : 'New' });
  }, []);
  useEffect(() => { if (!isNew) api.lead(id!).then(fill).catch((e) => setError(errorText(e))); }, [id, isNew, fill, setError]);

  const clean = (s: string) => s.trim() || null;
  const payload = (): UpsertLead => ({
    companyName: form.companyName.trim(), contactName: clean(form.contactName), phone: clean(form.phone), email: clean(form.email),
    city: clean(form.city), state: clean(form.state), source: clean(form.source), requirement: clean(form.requirement),
    nextFollowUp: form.nextFollowUp || null, status: form.status,
  });

  async function save(e: FormEvent) {
    e.preventDefault();
    await act('Saved.', () => (isNew ? api.createLead(payload()) : api.updateLead(lead!.id, payload())), (saved) => {
      fill(saved);
      if (isNew) navigate(`${LEAD_ROUTE}/${saved.id}`, { replace: true });
    });
  }
  const set = (k: keyof typeof emptyForm) => (e: { target: { value: string } }) => setForm({ ...form, [k]: e.target.value });

  return (
    <>
      <p className="crumbs"><Link to={LEAD_ROUTE}>Leads</Link> › {isNew ? 'New' : lead?.number ?? '…'}</p>
      <div className="page-head">
        <h1>{isNew ? 'New lead' : lead?.companyName ?? 'Lead'} {lead && <DocPill status={lead.status} />}</h1>
        {lead && (
          <div className="row-actions">
            {lead.status === 'Converted' && lead.customerId && can('enquiries', 'write') && (
              <Link className="button" to={`${ENQUIRY_ROUTE}/new?customerId=${lead.customerId}&leadId=${lead.id}`}>New enquiry</Link>
            )}
            {open && can(PAGE, 'update') && (
              <>
                <button disabled={busy} onClick={() => setConverting('')}>Convert to customer</button>
                <button className="link danger" disabled={busy} onClick={() => setLosing('')}>Mark lost</button>
              </>
            )}
            {lead.status !== 'Converted' && can(PAGE, 'delete') && (
              <button className="link danger" disabled={busy} onClick={() => confirm(`Delete lead ${lead.number}?`)
                && act('Deleted.', () => api.deleteLead(lead.id), () => navigate(LEAD_ROUTE))}>Delete</button>
            )}
          </div>
        )}
      </div>
      {(error || lookupError) && <p role="alert" className="error">{error ?? lookupError}</p>}
      {notice && <p role="status" className="ok">{notice}</p>}
      {lead?.status === 'Converted' && (
        <p className="hint">Converted to customer {lead.customerName}{lead.closedAt ? ` on ${fmtDate(lead.closedAt)}` : ''}.</p>
      )}
      {lead?.status === 'Lost' && <p className="error" role="note">Lost: {lead.lostReason}</p>}

      {converting !== null && lead && (
        <form className="card form-grid" aria-label="Convert lead" onSubmit={(e) => {
          e.preventDefault();
          void act('Converted. Raise the customer’s enquiry next.', () => api.convertLead(lead.id, converting || null),
            (l) => { fill(l); setConverting(null); });
        }}>
          <label className="span-all">Customer
            <select aria-label="Convert to" value={converting} onChange={(e) => setConverting(e.target.value)}>
              <option value="">Create a new customer “{lead.companyName}”</option>
              {customers.map((c) => <option key={c.id} value={c.id}>Link to {c.name}{c.city ? ` · ${c.city}` : ''}</option>)}
            </select>
          </label>
          <div className="actions">
            <button disabled={busy}>Convert</button>
            <button type="button" className="link" onClick={() => setConverting(null)}>Not now</button>
          </div>
        </form>
      )}
      {losing !== null && lead && (
        <form className="card form-grid" aria-label="Mark lead lost" onSubmit={(e) => {
          e.preventDefault();
          void act('Marked lost.', () => api.markLeadLost(lead.id, losing.trim()), (l) => { fill(l); setLosing(null); });
        }}>
          <label className="span-all">Why was it lost?<input required minLength={3} maxLength={500} value={losing}
            onChange={(e) => setLosing(e.target.value)} /></label>
          <div className="actions">
            <button className="danger" disabled={busy}>Mark lost</button>
            <button type="button" className="link" onClick={() => setLosing(null)}>Keep open</button>
          </div>
        </form>
      )}

      <form className="card" onSubmit={save} aria-label="Lead">
        <fieldset disabled={!editable || busy} className="form-grid">
          <label>Company<input required maxLength={200} value={form.companyName} onChange={set('companyName')} /></label>
          <label>Contact person<input maxLength={100} value={form.contactName} onChange={set('contactName')} /></label>
          <label>Phone<input maxLength={30} value={form.phone} onChange={set('phone')} /></label>
          <label>Email<input type="email" maxLength={320} value={form.email} onChange={set('email')} /></label>
          <label>City<input maxLength={100} value={form.city} onChange={set('city')} /></label>
          <label>State<input maxLength={100} list={STATE_LIST_ID} value={form.state} onChange={set('state')} /><IndianStateList /></label>
          <label>Source
            <input list="lead-sources" maxLength={50} value={form.source} onChange={set('source')} />
            <datalist id="lead-sources">{SOURCES.map((s) => <option key={s} value={s} />)}</datalist>
          </label>
          <label>Next follow-up<input type="date" min={isNew ? today() : undefined} value={form.nextFollowUp} onChange={set('nextFollowUp')} /></label>
          {editable && (
            <label>Stage
              <select aria-label="Stage" value={form.status} onChange={set('status')}>
                <option>New</option><option>Contacted</option><option>Qualified</option>
              </select>
            </label>
          )}
          <label className="span-all">Requirement<textarea rows={3} maxLength={1000} value={form.requirement} onChange={set('requirement')} /></label>
        </fieldset>
        {editable && (
          <div className="actions">
            <button disabled={busy || !form.companyName.trim()}>{busy ? 'Saving…' : 'Save'}</button>
          </div>
        )}
      </form>

      {lead && lead.enquiries.length > 0 && (
        <section className="card" aria-label="Enquiries">
          <h2>Enquiries</h2>
          <ul className="doc-links">{lead.enquiries.map((e) => (
            <li key={e.id}>{can('enquiries', 'read') ? <Link to={`${ENQUIRY_ROUTE}/${e.id}`}>{e.number}</Link> : e.number}
              {e.detail ? ` ${e.detail}` : ''} · {fmtDate(e.date)} <DocPill status={e.status} /></li>
          ))}</ul>
        </section>
      )}
    </>
  );
}
