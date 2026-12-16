import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { OrgSession } from '../../api/client';
import { calls, jsonResponse, perm, renderScreen, type Route } from '../../test/utils';
import { SessionsPage } from './SessionsPage';

const session = (over: Partial<OrgSession>): OrgSession => ({
  id: 's1', userId: 'u1', fullName: 'Demo Admin', email: 'admin@demo.com', role: 'SuperAdmin', createdAt: '2026-12-16T05:00:00Z',
  lastSeenAt: '2026-12-16T06:00:00Z', expiresAt: '2026-12-30T05:00:00Z', ipAddress: '10.0.0.1', userAgent: 'Mozilla/5.0 Chrome/140.0',
  current: true, canRevoke: false, ...over,
});
const LIST: Route = ['GET', '/api/sessions*', { page: 1, pageSize: 25, total: 2, items: [
  session({}),
  session({ id: 's2', userId: 'u2', fullName: 'Staff Person', email: 'staff@demo.com', role: 'User', ipAddress: '203.0.113.9',
    userAgent: 'ERP-Desktop/1.7.0 (win32)', current: false, canRevoke: true }),
] }];

describe('Master › Active Sessions screen', () => {
  beforeEach(() => { vi.spyOn(window, 'confirm').mockReturnValue(true); });
  const row = async (name: string) => (await screen.findByText(name)).closest('tr')!;

  it('lists who is signed in and where; the own session has no buttons', async () => {
    renderScreen(<SessionsPage />, [perm('sessions', 'VRD')], [LIST]);
    const staff = await row('Staff Person');
    expect(staff).toHaveTextContent('Desktop app 1.7.0 on Windows');
    expect(staff).toHaveTextContent('203.0.113.9');
    const own = await row('Demo Admin');
    expect(own).toHaveTextContent('This device');
    expect(within(own).queryByRole('button')).toBeNull();
  });

  it('ends one session, or all sessions of a user', async () => {
    const { fetch } = renderScreen(<SessionsPage />, [perm('sessions', 'VRD')],
      [['DELETE', '/api/sessions/s2', undefined], ['POST', '/api/sessions/revoke-user/u2', { revoked: 3 }], LIST]);
    await userEvent.click(within(await row('Staff Person')).getByRole('button', { name: 'Sign out' }));
    expect(await screen.findByRole('status')).toHaveTextContent('Staff Person was signed out on that device.');
    expect(calls(fetch)).toContain('DELETE /api/sessions/s2');

    await userEvent.click(within(await row('Staff Person')).getByRole('button', { name: 'Sign out everywhere' }));
    expect(await screen.findByText(/signed out everywhere \(3 sessions\)/)).toBeInTheDocument();
  });

  it('signs everyone out only after confirming, and shows errors', async () => {
    const { fetch } = renderScreen(<SessionsPage />, [perm('sessions', 'VRD')],
      [['POST', '/api/sessions/revoke-everyone', jsonResponse({ title: 'Not now' }, 403)], LIST]);
    vi.mocked(window.confirm).mockReturnValueOnce(false);
    const button = await screen.findByRole('button', { name: 'Sign out everyone' });
    await userEvent.click(button);
    expect(calls(fetch).some((c) => c.includes('revoke-everyone'))).toBe(false);
    await userEvent.click(button);
    expect(await screen.findByRole('alert')).toHaveTextContent('Not now');
  });

  it('is view-only without the delete right, and searches on the server', async () => {
    const { fetch } = renderScreen(<SessionsPage />, [perm('sessions', 'VR')], [LIST]);
    await row('Staff Person');
    expect(screen.queryByRole('button', { name: /sign out/i })).toBeNull();
    await userEvent.type(screen.getByLabelText('Search'), '203.0');
    await vi.waitFor(() => expect(calls(fetch).some((c) => c.includes('search=203.0'))).toBe(true));
  });
});
