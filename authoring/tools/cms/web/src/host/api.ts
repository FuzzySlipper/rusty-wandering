export interface ValidationIssue { path?: string; message: string }

export class ApiError extends Error {
  readonly status: number;
  readonly issues: ValidationIssue[];

  constructor(message: string, status: number, issues: ValidationIssue[] = []) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.issues = issues;
  }
}

/**
 * Studio proxies the plugin's service at `ctx.extBase`, so every request and every file URL the service returns gets
 * that base. The service names its file mounts (`/media/golden/`, …) at `/api/mounts`; a string in a JSON answer that
 * starts with one of them is rebased, so pages use the URLs they are given as they are.
 */
let base = '';
let studio = '';
let mounts: string[] = [];

export async function attachApiBase(extBase: string, studioApiBase: string): Promise<void> {
  base = extBase.replace(/\/+$/, '');
  studio = studioApiBase.replace(/\/+$/, '');
  // Not apiRequest: on a remount the mounts from the first would rebase this answer's own mount names.
  mounts = (await request<{ mounts: string[] }>(serverUrl('/api/mounts'), {})).mounts;
}

/** A service path (`/api/…` or a file under a mount) as the browser reaches it. */
export const serverUrl = (path: string): string => (path.startsWith('/') ? base + path : path);

/** Studio's own API for this project (reviews, catalog). */
export const studioUrl = (path: string): string => studio + path;

function rebase(value: unknown): unknown {
  if (typeof value === 'string') {
    return value.startsWith('/') && mounts.some(mount => value.startsWith(mount)) ? base + value : value;
  }
  if (Array.isArray(value)) return value.map(rebase);
  if (value && typeof value === 'object') {
    const out: Record<string, unknown> = {};
    for (const [key, item] of Object.entries(value)) out[key] = rebase(item);
    return out;
  }
  return value;
}

export interface RequestOptions {
  method?: 'GET' | 'POST' | 'PUT' | 'DELETE';
  body?: unknown;
  signal?: AbortSignal;
}

async function request<T>(url: string, options: RequestOptions): Promise<T> {
  const { method = 'GET', body, signal } = options;
  const init: RequestInit = { method, signal };
  if (body !== undefined) {
    init.headers = { 'Content-Type': 'application/json' };
    init.body = JSON.stringify(body);
  }
  const response = await fetch(url, init);
  let data: Record<string, unknown> = {};
  try {
    data = (await response.json()) as Record<string, unknown>;
  } catch {
    // Fall back to status message below if non-JSON error body.
  }
  if (!response.ok) {
    const message = typeof data.error === 'string' ? data.error : `Request failed (${response.status})`;
    const issues = Array.isArray(data.issues) ? (data.issues as ValidationIssue[]) : [];
    throw new ApiError(message, response.status, issues);
  }
  return data as T;
}

/** A request to the plugin's service; file URLs in the answer come back rebased. */
export async function apiRequest<T>(path: string, options: RequestOptions = {}): Promise<T> {
  return rebase(await request<T>(serverUrl(path), options)) as T;
}

/** A request to Studio's API for this project. */
export function studioRequest<T>(path: string, options: RequestOptions = {}): Promise<T> {
  return request<T>(studioUrl(path), options);
}

export function isAbortError(error: unknown): boolean {
  return error instanceof DOMException && error.name === 'AbortError';
}
