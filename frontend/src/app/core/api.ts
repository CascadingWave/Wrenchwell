import { HttpClient, HttpErrorResponse, HttpParams } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';

/** application/problem+json from the API (TA section 18). */
export interface Problem {
  type: string;
  title: string;
  status: number;
  detail: string;
  traceId?: string;
  errors?: Record<string, string[]>;
}

/** A failed call, classified for the screen states of ui-spec section 5. */
export class ApiError extends Error {
  constructor(
    readonly status: number,
    readonly problem: Problem | null,
    readonly body: unknown,
    /** Raw Retry-After header of a 429 (seconds or an HTTP date), C-14. */
    readonly retryAfter: string | null = null,
  ) {
    super(problem?.detail ?? `HTTP ${status}`);
  }

  get kind(): 'unavailable' | 'validation' | 'denied' | 'not-found' | 'conflict' | 'unauthenticated' | 'rate-limited' | 'error' {
    if (this.status === 0 || this.status === 502 || this.status === 503 || this.status === 504) return 'unavailable';
    if (this.status === 429) return 'rate-limited';
    if (this.status === 400 || this.status === 422) return 'validation';
    if (this.status === 401) return 'unauthenticated';
    if (this.status === 403) return 'denied';
    if (this.status === 404) return 'not-found';
    if (this.status === 409 || this.status === 412) return 'conflict';
    return 'error';
  }

  /** C-14: seconds to wait before trying again, from Retry-After (seconds or an HTTP date); 60 when missing or unreadable. */
  get retryAfterSeconds(): number {
    return retryAfterSeconds(this.retryAfter);
  }

  fieldErrors(): Record<string, string> {
    const out: Record<string, string> = {};
    for (const [k, v] of Object.entries(this.problem?.errors ?? {})) out[k] = v[0];
    return out;
  }
}

/** Fallback wait when a 429 carries no readable Retry-After (C-14). */
export const DEFAULT_RETRY_AFTER_SECONDS = 60;

/** Parses a Retry-After value: whole seconds, or an HTTP date (seconds from now, rounded up, at least 1). */
export function retryAfterSeconds(value: string | null | undefined, now: number = Date.now()): number {
  const v = (value ?? '').trim();
  if (/^\d+$/.test(v)) return Math.max(1, Number(v));
  const at = v ? Date.parse(v) : NaN;
  if (!Number.isNaN(at)) return Math.max(1, Math.ceil((at - now) / 1000));
  return DEFAULT_RETRY_AFTER_SECONDS;
}

export interface Page<T> {
  items: T[];
  total: number;
  pageNumber: number;
  pageSize: number;
}

/** Thin promise-based client over HttpClient. Relative URLs only, so Angular attaches the XSRF header. */
@Injectable({ providedIn: 'root' })
export class Api {
  private readonly http = inject(HttpClient);
  private readonly base = '/api/v1';
  /**
   * MOB-25 (Run 3 R7b, F135): no connection, for the shell's banner: the browser is offline (navigator.onLine and its offline and
   * online events, set by the banner) or the last call got no answer at all (status 0); the next answer clears it.
   */
  readonly down = signal(false);

  get<T>(path: string, query?: Record<string, string | number | boolean | null | undefined>): Promise<T> {
    let params = new HttpParams();
    for (const [k, v] of Object.entries(query ?? {})) if (v !== null && v !== undefined && v !== '') params = params.set(k, String(v));
    return this.call(this.http.get<T>(this.base + path, { params }));
  }

  /** GET that also returns the response headers (Run 6 R2b CO-R6-5: X-Total-Rows / X-Truncated on the calibration list). Additive. */
  async getWithHeaders<T>(path: string, query?: Record<string, string | number | boolean | null | undefined>): Promise<{ body: T; header: (name: string) => string | null }> {
    let params = new HttpParams();
    for (const [k, v] of Object.entries(query ?? {})) if (v !== null && v !== undefined && v !== '') params = params.set(k, String(v));
    const res = await this.call(this.http.get<T>(this.base + path, { params, observe: 'response' }));
    return { body: res.body as T, header: (name) => res.headers.get(name) };
  }

  /** headers: optional per-call headers (Run 3: X-Client-Operation-Id on work order creates; not an interceptor). */
  post<T>(path: string, body: unknown = {}, headers?: Record<string, string>): Promise<T> {
    return this.call(headers ? this.http.post<T>(this.base + path, body, { headers }) : this.http.post<T>(this.base + path, body));
  }

  /** POST that also returns the response headers (Run 3 R1b: Idempotent-Replayed on a work order create replay). */
  async postWithHeaders<T>(path: string, body: unknown, headers: Record<string, string>): Promise<{ body: T; header: (name: string) => string | null }> {
    const res = await this.call(this.http.post<T>(this.base + path, body, { headers, observe: 'response' }));
    return { body: res.body as T, header: (name) => res.headers.get(name) };
  }

  /** headers: optional per-call headers (Run 9 R4: X-Client-Operation-Id on the people and access edits). */
  put<T>(path: string, body: unknown, headers?: Record<string, string>): Promise<T> {
    return this.call(headers ? this.http.put<T>(this.base + path, body, { headers }) : this.http.put<T>(this.base + path, body));
  }

  /** PATCH with only the changed fields (Run 3 work order office fields). */
  patch<T>(path: string, body: unknown): Promise<T> {
    return this.call(this.http.patch<T>(this.base + path, body));
  }

  /** POST that returns a file (for example a CSV report); the name comes from Content-Disposition. */
  async postFile(path: string, query?: Record<string, string | number | null | undefined>): Promise<{ blob: Blob; name: string }> {
    let params = new HttpParams();
    for (const [k, v] of Object.entries(query ?? {})) if (v !== null && v !== undefined && v !== '') params = params.set(k, String(v));
    const res = await this.call(this.http.post(this.base + path, {}, { params, observe: 'response', responseType: 'blob' }));
    const disposition = res.headers.get('Content-Disposition') ?? '';
    const name = /filename\*?=(?:UTF-8'')?"?([^";]+)"?/i.exec(disposition)?.[1] ?? 'download';
    return { blob: res.body ?? new Blob(), name: decodeURIComponent(name) };
  }

  private async call<T>(obs: import('rxjs').Observable<T>): Promise<T> {
    try {
      const r = await firstValueFrom(obs);
      this.down.set(!navigator.onLine); // an answer from the cache while offline must not clear the banner (R7 E2E)
      return r;
    } catch (e) {
      if (e instanceof HttpErrorResponse) {
        this.down.set(!e.status);
        const body = e.error;
        const problem = body && typeof body === 'object' && 'status' in body && 'title' in body ? (body as Problem) : null;
        throw new ApiError(e.status, problem, body, e.headers?.get('Retry-After') ?? null);
      }
      throw e;
    }
  }
}
