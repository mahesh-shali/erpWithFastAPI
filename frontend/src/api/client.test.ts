import { describe, expect, it, vi } from 'vitest';
import { ApiError, request, refreshSession, sessionMark, setUnauthorizedHandler, storeSession } from './client';
import { demoUser, jsonResponse, signIn } from '../test/utils';

describe('request()', () => {
  it('sends our client header and leaves the session to the cookies: no token anywhere', async () => {
    signIn();
    const f = vi.spyOn(globalThis, 'fetch').mockResolvedValue(jsonResponse({ ok: 1 }));
    await request('/api/x');
    const init = f.mock.calls[0][1]!;
    const headers = init.headers as Headers;
    expect(headers.get('X-ERP-Client')).toBe('web');
    expect(headers.has('Authorization')).toBe(false);
    expect(init.credentials).toBe('same-origin');
  });

  it('throws ApiError with server problem title', async () => {
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(jsonResponse({ title: 'Insufficient stock' }, 400));
    await expect(request('/api/orders')).rejects.toMatchObject({ status: 400, message: 'Insufficient stock' });
  });

  it('uses FastAPI "detail" field for errors', async () => {
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(jsonResponse({ detail: 'Rate limit exceeded' }, 429));
    const err = (await request('/ai/chat').catch((e: unknown) => e)) as ApiError;
    expect(err).toBeInstanceOf(ApiError);
    expect(err.status).toBe(429);
  });

  it('calls unauthorized handler on 401', async () => {
    const handler = vi.fn();
    setUnauthorizedHandler(handler);
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(jsonResponse({}, 401));
    await request('/api/x').catch(() => undefined);
    expect(handler).toHaveBeenCalledOnce();
    setUnauthorizedHandler(null);
  });

  it('returns undefined for 204', async () => {
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(new Response(null, { status: 204 }));
    await expect(request('/api/x', { method: 'DELETE' })).resolves.toBeUndefined();
  });

  it('refreshes the session on 401 and retries once', async () => {
    signIn();
    const f = vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(jsonResponse({}, 401))                                    // original call
      .mockResolvedValueOnce(jsonResponse({ expiresAt: 'x', user: { id: 'u' } })) // refresh
      .mockResolvedValueOnce(jsonResponse({ ok: 1 }));                                 // retry
    await expect(request('/api/x')).resolves.toEqual({ ok: 1 });
    expect(f.mock.calls[1][0]).toBe('/api/auth/refresh');
    expect(f).toHaveBeenCalledTimes(3);
  });

  it('signs out when the refresh is also rejected', async () => {
    signIn();
    const handler = vi.fn();
    setUnauthorizedHandler(handler);
    const f = vi.spyOn(globalThis, 'fetch').mockResolvedValue(jsonResponse({}, 401));
    await expect(request('/api/x')).rejects.toMatchObject({ status: 401 });
    expect(f).toHaveBeenCalledTimes(2); // original + one refresh, no loop
    expect(handler).toHaveBeenCalledOnce();
    setUnauthorizedHandler(null);
  });

  it('does not try to refresh for auth endpoints (e.g. wrong password)', async () => {
    const f = vi.spyOn(globalThis, 'fetch').mockResolvedValue(jsonResponse({ title: 'Invalid' }, 401));
    await request('/api/auth/login', { method: 'POST' }).catch(() => undefined);
    expect(f).toHaveBeenCalledOnce();
  });

  it('shares one refresh between concurrent 401s', async () => {
    signIn();
    let renewed = false;
    const f = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input) => {
      if (input === '/api/auth/refresh') { renewed = true; return jsonResponse({ expiresAt: 'x', user: {} }); }
      return renewed ? jsonResponse({ ok: 1 }) : jsonResponse({}, 401);
    });
    await Promise.all([request('/api/a'), request('/api/b'), request('/api/c')]);
    expect(f.mock.calls.filter(([u]) => u === '/api/auth/refresh')).toHaveLength(1);
  });

  it('does not renew again when another tab did so meanwhile', async () => {
    signIn();
    const f = vi.spyOn(globalThis, 'fetch');
    const mark = sessionMark();                                  // this tab sends a request ...
    storeSession({ expiresAt: 'x', user: demoUser });            // ... another tab renews the session ...
    await expect(refreshSession(mark)).resolves.toBe(true);      // ... so ours only has to be repeated
    expect(f).not.toHaveBeenCalled();
  });
});
