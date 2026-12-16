import { useCallback, useEffect, useState } from 'react';
import { api, type OrgSession, type PagedResult } from '../../api/client';
import { usePermissions } from '../../auth/PermissionsContext';
import { deviceLabel } from '../../components/deviceLabel';
import { errorText } from '../inventory/format';
import { Pager } from '../sales/shared';

const fmt = (iso: string) => new Date(iso).toLocaleString();
const count = (n: number) => `${n} session${n === 1 ? '' : 's'}`;

/**
 * Master › Active Sessions: everyone signed in to the organization, and signing them out after an incident. Takes effect on
 * the user's next request. The API decides who may be signed out (`canRevoke`).
 */
export function SessionsPage() {
  const { can } = usePermissions();
  const [data, setData] = useState<PagedResult<OrgSession> | null>(null);
  const [search, setSearch] = useState('');
  const [query, setQuery] = useState({ search: '', page: 1 });
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  // Wait until typing stops, then start at page 1.
  useEffect(() => {
    const t = setTimeout(() => setQuery((q) => (q.search === search ? q : { search, page: 1 })), 300);
    return () => clearTimeout(t);
  }, [search]);

  const load = useCallback(async () => {
    try { setData(await api.orgSessions(query.search, query.page)); } catch (e) { setError(errorText(e)); }
  }, [query]);
  useEffect(() => { void load(); }, [load]);

  async function run(question: string, action: () => Promise<string>) {
    if (!confirm(question)) return;
    setError(null);
    setNotice(null);
    try { setNotice(await action()); } catch (e) { setError(errorText(e)); }
    await load();
  }

  const endOne = (s: OrgSession) => run(`Sign out ${s.fullName} on ${deviceLabel(s.userAgent)}?`, async () => {
    await api.revokeOrgSession(s.id);
    return `${s.fullName} was signed out on that device.`;
  });
  const endUser = (s: OrgSession) => run(`Sign out ${s.fullName} on every device?`, async () => {
    const r = await api.revokeUserSessions(s.userId);
    return `${s.fullName} was signed out everywhere (${count(r.revoked)}).`;
  });
  const endEveryone = () => run('Sign out everyone except you? Unsaved work on their screens is lost.', async () => {
    const r = await api.revokeEveryone();
    return `Signed out ${count(r.revoked)}.`;
  });

  const mayEnd = can('sessions', 'delete');
  return (
    <>
      <div className="page-head">
        <h1>Active Sessions</h1>
        {mayEnd && <button className="danger" onClick={() => void endEveryone()}>Sign out everyone</button>}
      </div>
      <p className="hint">
        Someone you don&apos;t recognise? Sign the user out everywhere, then give them a new password in Settings › Users:
        a person who knows the password could sign in again.
      </p>
      {error && <p role="alert" className="error">{error}</p>}
      {notice && <p role="status" className="hint">{notice}</p>}
      <div className="card">
        <label>Search
          <input type="search" value={search} placeholder="Name, email or IP address" onChange={(e) => setSearch(e.target.value)} />
        </label>
        <div className="table-wrap">
          <table aria-label="Active sessions">
            <thead>
              <tr><th>User</th><th>Role</th><th>Device</th><th>IP address</th><th>Signed in</th><th>Last active</th><th>Actions</th></tr>
            </thead>
            <tbody>
              {data?.items.map((s) => (
                <tr key={s.id}>
                  <td>{s.fullName}<br /><span className="hint">{s.email}</span></td>
                  <td><span className={`role role-${s.role.toLowerCase()}`}>{s.role}</span></td>
                  <td>{deviceLabel(s.userAgent)} {s.current && <span className="badge">This device</span>}</td>
                  <td>{s.ipAddress ?? '—'}</td>
                  <td>{fmt(s.createdAt)}</td>
                  <td>{fmt(s.lastSeenAt)}</td>
                  <td className="row-actions">
                    {mayEnd && s.canRevoke && (
                      <>
                        <button className="link" onClick={() => void endOne(s)}>Sign out</button>
                        <button className="link danger" onClick={() => void endUser(s)}>Sign out everywhere</button>
                      </>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
        {data?.items.length === 0 && <p className="hint">No sessions found.</p>}
        {data && <Pager page={data.page} total={data.total} pageSize={data.pageSize} onPage={(page) => setQuery((q) => ({ ...q, page }))} />}
      </div>
    </>
  );
}
