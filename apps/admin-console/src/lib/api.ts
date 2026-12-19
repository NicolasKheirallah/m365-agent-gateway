import type { ApiErrorPayload } from './types';

const KEY_STORAGE = 'm365-admin-key';
export const AUTH_EXPIRED_EVENT = 'm365-admin-auth-expired';

export function getAdminKey(): string {
  try {
    return sessionStorage.getItem(KEY_STORAGE) ?? '';
  } catch {
    return '';
  }
}

export function setAdminKey(key: string): void {
  try {
    if (key) sessionStorage.setItem(KEY_STORAGE, key);
    else sessionStorage.removeItem(KEY_STORAGE);
  } catch {
    // A browser with disabled sessionStorage cannot hold a session; the login call will fail closed.
  }
}

export class ApiError extends Error {
  readonly status: number;
  readonly code?: string;
  readonly errors: string[];
  readonly warnings: string[];

  constructor(message: string, status: number, payload?: ApiErrorPayload) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.code = payload?.code ?? payload?.error;
    this.errors = Array.isArray(payload?.errors) ? payload.errors : [];
    this.warnings = Array.isArray(payload?.warnings) ? payload.warnings : [];
  }
}

export async function apiFetch<T>(path: string, init: RequestInit = {}): Promise<T> {
  const key = getAdminKey();
  const headers = new Headers(init.headers);
  headers.set('Accept', 'application/json');
  if (init.body && !headers.has('Content-Type')) headers.set('Content-Type', 'application/json');
  if (key) headers.set('Authorization', `Bearer ${key}`);

  let response: Response;
  try {
    response = await fetch(path, { ...init, headers });
  } catch {
    throw new ApiError('The gateway could not be reached. Check that it is running and retry.', 0);
  }

  const text = await response.text();
  let payload: unknown;
  if (text) {
    try {
      payload = JSON.parse(text);
    } catch {
      payload = undefined;
    }
  }

  if (!response.ok) {
    const errorPayload = (payload ?? {}) as ApiErrorPayload;
    const message =
      errorPayload.message ??
      (typeof errorPayload.error === 'string' && errorPayload.error !== 'internal_error'
        ? errorPayload.error
        : `The gateway returned HTTP ${response.status}.`);
    if (response.status === 401 && key) {
      window.dispatchEvent(new CustomEvent(AUTH_EXPIRED_EVENT));
    }
    throw new ApiError(message, response.status, errorPayload);
  }

  return payload as T;
}

export function apiGet<T>(path: string, signal?: AbortSignal): Promise<T> {
  return apiFetch<T>(path, { method: 'GET', signal });
}

export function apiPost<T>(path: string, body: unknown): Promise<T> {
  return apiFetch<T>(path, { method: 'POST', body: JSON.stringify(body) });
}

export function apiPut<T>(path: string, body: unknown): Promise<T> {
  return apiFetch<T>(path, { method: 'PUT', body: JSON.stringify(body) });
}

/**
 * Extracts a safe attachment filename from Content-Disposition. RFC 5987 `filename*` takes
 * precedence; only that parameter is percent-decoded. Path components and control characters
 * are stripped and malformed values fall back to the caller's fixed name.
 */
export function parseContentDispositionFilename(disposition: string, fallbackName: string): string {
  const params = new Map<string, string>();
  const pattern = /(?:^|;)\s*([^=\s;]+)\s*=\s*(?:"((?:\\.|[^"\\])*)"|([^;]*))/g;
  for (const match of disposition.matchAll(pattern)) {
    const key = match[1].toLowerCase();
    const raw = match[2] !== undefined ? match[2].replace(/\\(.)/g, '$1') : (match[3] ?? '').trim();
    if (key === 'filename' || key === 'filename*') params.set(key, raw);
  }
  const clean = (value: string | undefined): string | undefined => {
    if (!value) return undefined;
    const base = value.split(/[\\/]/).pop()?.replace(/[\u0000-\u001f\u007f]/g, '').trim();
    return base && base !== '.' && base !== '..' ? base : undefined;
  };
  let extended: string | undefined;
  const rawExtended = params.get('filename*');
  if (rawExtended) {
    const parts = rawExtended.split("'");
    if (parts.length >= 3) {
      const charset = parts[0].trim().toLowerCase();
      const encoded = parts.slice(2).join("'");
      try {
        if (!charset || charset === 'utf-8') {
          extended = decodeURIComponent(encoded);
        } else {
          const binary = encoded.replace(/%([0-9a-f]{2})/gi, (_, hex: string) => String.fromCharCode(parseInt(hex, 16)));
          const bytes = Uint8Array.from(binary, (character) => character.charCodeAt(0));
          extended = new TextDecoder(charset).decode(bytes);
        }
      } catch {
        extended = undefined;
      }
    }
  }
  return clean(extended) ?? clean(params.get('filename')) ?? fallbackName;
}

export async function apiDownload(path: string, fallbackName: string): Promise<string> {
  const key = getAdminKey();
  const headers = new Headers();
  if (key) headers.set('Authorization', `Bearer ${key}`);
  let response: Response;
  try {
    response = await fetch(path, { method: 'GET', headers });
  } catch {
    throw new ApiError('The gateway could not be reached. Check that it is running and retry.', 0);
  }
  if (!response.ok) {
    if (response.status === 401 && key) window.dispatchEvent(new CustomEvent(AUTH_EXPIRED_EVENT));
    throw new ApiError(`The download failed with HTTP ${response.status}.`, response.status);
  }
  const disposition = response.headers.get('Content-Disposition') ?? '';
  const fileName = parseContentDispositionFilename(disposition, fallbackName);
  const blob = await response.blob();
  const url = URL.createObjectURL(blob);
  const anchor = document.createElement('a');
  anchor.href = url;
  anchor.download = fileName;
  try {
    document.body.appendChild(anchor);
    anchor.click();
  } finally {
    anchor.remove();
    // Give the browser a task to start consuming the blob before revoking its URL.
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  }
  return fileName;
}

export function errorMessage(error: unknown): string {
  if (error instanceof ApiError) {
    if (error.errors.length > 0) return error.errors.join(' ');
    return error.message;
  }
  if (error instanceof Error) return error.message;
  return 'An unexpected error occurred.';
}
