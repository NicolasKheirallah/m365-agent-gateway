import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { AUTH_EXPIRED_EVENT, apiDownload, apiFetch, apiPost, ApiError, errorMessage, getAdminKey, parseContentDispositionFilename, setAdminKey } from './api';

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
}

describe('admin API client', () => {
  beforeEach(() => {
    sessionStorage.clear();
    vi.restoreAllMocks();
  });

  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('stores the administrator credential only in sessionStorage and attaches it as a bearer token', async () => {
    setAdminKey('m365adm_example-key');
    expect(sessionStorage.getItem('m365-admin-key')).toBe('m365adm_example-key');
    expect(localStorage.getItem('m365-admin-key')).toBeNull();
    const fetchMock = vi.fn().mockResolvedValue(jsonResponse({ ok: true }));
    vi.stubGlobal('fetch', fetchMock);

    await expect(apiFetch<{ ok: boolean }>('/api/admin/session')).resolves.toEqual({ ok: true });
    const [, init] = fetchMock.mock.calls[0] as [string, RequestInit];
    const headers = init.headers as Headers;
    expect(headers.get('Authorization')).toBe('Bearer m365adm_example-key');
    expect(headers.get('Accept')).toBe('application/json');
  });

  it('serializes POST bodies as JSON and omits Authorization when signed out', async () => {
    const fetchMock = vi.fn().mockResolvedValue(jsonResponse({ id: 'x' }));
    vi.stubGlobal('fetch', fetchMock);
    await apiPost('/api/admin/policies/simulate', { agentId: 'a', tool: 't', arguments: { query: 'x' } });
    const [, init] = fetchMock.mock.calls[0] as [string, RequestInit];
    const headers = init.headers as Headers;
    expect(init.method).toBe('POST');
    expect(headers.get('Content-Type')).toBe('application/json');
    expect(headers.get('Authorization')).toBeNull();
    expect(JSON.parse(String(init.body))).toEqual({ agentId: 'a', tool: 't', arguments: { query: 'x' } });
  });

  it('surfaces structured API errors including validation details and warnings', async () => {
    const payload = {
      error: 'invalid_policy',
      message: 'The policy could not be created.',
      errors: ['Rule id is required.'],
      warnings: ['Allow rule is shadowed.'],
    };
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(jsonResponse(payload, 400)));
    const error = await apiFetch('/api/admin/policies', { method: 'POST', body: '{}' }).catch((reason: unknown) => reason);
    expect(error).toBeInstanceOf(ApiError);
    const apiError = error as ApiError;
    expect(apiError.status).toBe(400);
    expect(apiError.code).toBe('invalid_policy');
    expect(apiError.errors).toEqual(['Rule id is required.']);
    expect(apiError.warnings).toEqual(['Allow rule is shadowed.']);
    expect(errorMessage(apiError)).toBe('Rule id is required.');
  });

  it('emits an expiry event only for an authenticated 401 and clears nothing itself', async () => {
    setAdminKey('m365adm_expiring-key');
    const listener = vi.fn();
    window.addEventListener(AUTH_EXPIRED_EVENT, listener);
    vi.stubGlobal(
      'fetch',
      vi.fn().mockImplementation(async () => jsonResponse({ error: 'unauthorized', message: 'Authentication is required.' }, 401)),
    );
    await expect(apiFetch('/api/admin/overview')).rejects.toMatchObject({ status: 401 });
    expect(listener).toHaveBeenCalledTimes(1);
    expect(getAdminKey()).toBe('m365adm_expiring-key');

    setAdminKey('');
    await expect(apiFetch('/api/admin/overview')).rejects.toMatchObject({ status: 401 });
    expect(listener).toHaveBeenCalledTimes(1);
    window.removeEventListener(AUTH_EXPIRED_EVENT, listener);
  });

  it('fails with a useful message for network errors and non-JSON gateway failures', async () => {
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new TypeError('Failed to fetch')));
    await expect(apiFetch('/api/admin/overview')).rejects.toMatchObject({
      status: 0,
      message: expect.stringContaining('could not be reached'),
    });

    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response('<html>bad gateway</html>', { status: 502 })));
    await expect(apiFetch('/api/admin/overview')).rejects.toMatchObject({
      status: 502,
      message: 'The gateway returned HTTP 502.',
    });
  });

  it('clears the credential when sessionStorage is set to an empty key', () => {
    setAdminKey('m365adm_something');
    setAdminKey('');
    expect(getAdminKey()).toBe('');
  });

  it('downloads authenticated audit exports using the server filename and cleans up the object URL', async () => {
    setAdminKey('m365adm_export-key');
    const fetchMock = vi.fn().mockResolvedValue(
      new Response('{"formatVersion":1}', {
        status: 200,
        headers: {
          'Content-Type': 'application/json',
          'Content-Disposition': 'attachment; filename="m365-audit-export-20261219T020000Z.json"',
        },
      }),
    );
    vi.stubGlobal('fetch', fetchMock);
    const originalCreate = URL.createObjectURL;
    const originalRevoke = URL.revokeObjectURL;
    const createObjectURL = vi.fn(() => 'blob:audit-export-fixture');
    const revokeObjectURL = vi.fn();
    Object.defineProperty(URL, 'createObjectURL', { value: createObjectURL, configurable: true, writable: true });
    Object.defineProperty(URL, 'revokeObjectURL', { value: revokeObjectURL, configurable: true, writable: true });
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
    vi.useFakeTimers();
    try {
      await expect(apiDownload('/api/admin/audit/export?limit=50&outcome=denied', 'fallback.json')).resolves.toBe(
        'm365-audit-export-20261219T020000Z.json',
      );
      const [, init] = fetchMock.mock.calls[0] as [string, RequestInit];
      expect((init.headers as Headers).get('Authorization')).toBe('Bearer m365adm_export-key');
      expect(click).toHaveBeenCalledTimes(1);
      const anchor = click.mock.instances[0] as unknown as HTMLAnchorElement;
      expect(anchor.download).toBe('m365-audit-export-20261219T020000Z.json');
      expect(anchor.getAttribute('href')).toBe('blob:audit-export-fixture');
      expect(anchor.isConnected).toBe(false);
      expect(createObjectURL).toHaveBeenCalledTimes(1);
      expect(revokeObjectURL).not.toHaveBeenCalled();
      vi.runAllTimers();
      expect(revokeObjectURL).toHaveBeenCalledWith('blob:audit-export-fixture');

      vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response('', { status: 401 })));
      await expect(apiDownload('/api/admin/audit/export', 'fallback.json')).rejects.toMatchObject({ status: 401 });
    } finally {
      vi.useRealTimers();
      click.mockRestore();
      if (originalCreate) Object.defineProperty(URL, 'createObjectURL', { value: originalCreate, configurable: true, writable: true });
      else delete (URL as unknown as Record<string, unknown>).createObjectURL;
      if (originalRevoke) Object.defineProperty(URL, 'revokeObjectURL', { value: originalRevoke, configurable: true, writable: true });
      else delete (URL as unknown as Record<string, unknown>).revokeObjectURL;
    }
  });

  it('parses RFC 5987 filenames, prefers filename*, and rejects path or malformed values', () => {
    expect(parseContentDispositionFilename('attachment; filename="plain%20name.json"', 'fallback.json')).toBe('plain%20name.json');
    expect(parseContentDispositionFilename("attachment; filename*=UTF-8''m365%20audit%20%E2%9C%93.json", 'fallback.json')).toBe('m365 audit ✓.json');
    expect(parseContentDispositionFilename("attachment; filename=\"ignored.json\"; filename*=UTF-8''preferred.json", 'fallback.json')).toBe('preferred.json');
    expect(parseContentDispositionFilename('attachment; filename="semi;colon.json"', 'fallback.json')).toBe('semi;colon.json');
    expect(parseContentDispositionFilename('attachment; filename="../../etc/passwd"', 'fallback.json')).toBe('passwd');
    expect(parseContentDispositionFilename('attachment; filename="bad%ZZ.json"', 'fallback.json')).toBe('bad%ZZ.json');
    expect(parseContentDispositionFilename("attachment; filename*=UTF-8''bad%ZZ.json", 'fallback.json')).toBe('fallback.json');
    expect(parseContentDispositionFilename('attachment; filename=".."', 'fallback.json')).toBe('fallback.json');
  });
});
