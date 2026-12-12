// Run 8 MR8-02: the typed fetch client. Bearer + the request-context headers on every call, problem+json parsing,
// Idempotent-Replayed, and the 426/412/409/401 mappings the queue depends on (OfflineSync SQ-5). One logger with an
// allow-list of fields (R8-03): no token, credential, body or work order text is ever logged.
import { log } from '../diag/log';
import * as serverClock from '../auth/serverClock';

export type Problem = {
  type?: string;
  title?: string;
  status: number;
  detail?: string;
  code?: string;
  errors?: Record<string, string[]>;
  minVersion?: string;
  updateUrl?: string;
  current?: unknown; // 412 concurrency: the server's whole current record (SA-1)
  traceId?: string;
};

export type ApiResult<T> =
  | { kind: 'ok'; status: number; body: T; replayed: boolean; serverDate?: string }
  | { kind: 'problem'; status: number; problem: Problem; replayed: false; retryAfterSeconds?: number }
  | { kind: 'network'; error: string };

export type RequestContext = {
  deviceId?: string;
  clockOffsetMs?: number;
  appVersion: string;
  platform: 'ios' | 'android' | 'web';
};

export type TokenSource = {
  access: () => string | null;
  /**
   * single-flight refresh (F8); resolves to the new access token, null when the SERVER refused (online re-auth
   * needed), or 'unreachable' when the network failed (review fix R1b-2: a dead zone is not a refusal - the caller
   * keeps its state and retries, F6).
   */
  refresh: () => Promise<string | null | 'unreachable'>;
};

/** W4b (MR8-02-AC2): the longest X-Client-Operation-Id the client sends (the queue refuses longer ids at enqueue too). */
export const OperationIdMaxLength = 200;

/** W4b (MR8-02-AC2): refused BEFORE sending - an operation id over 200 characters never reaches fetch. */
export class OperationIdRefusedError extends Error {
  constructor() { super(`An operation id may be at most ${OperationIdMaxLength} characters; the request was not sent.`); }
}

/** W4b (MR8-02-AC4 / MR8-16-AC2): Retry-After as seconds (delta-seconds or an HTTP date); undefined when absent or unreadable. */
export function retryAfterSeconds(value: string | null | undefined, nowMs = Date.now()): number | undefined {
  if (value === null || value === undefined) return undefined;
  const text = value.trim();
  if (/^\d+$/.test(text)) return Number(text);
  const at = Date.parse(text);
  if (Number.isNaN(at)) return undefined;
  return Math.max(0, Math.ceil((at - nowMs) / 1000));
}

export class ApiClient {
  private readonly contextOf: () => RequestContext;

  constructor(
    private readonly base: string,
    context: RequestContext | (() => RequestContext),
    private readonly tokens: TokenSource,
    private readonly fetchImpl: typeof fetch = fetch,
  ) {
    // review fix R1b-6: the context may be a PROVIDER, so the device id learned at sign-in reaches later requests
    this.contextOf = typeof context === 'function' ? context : () => context;
  }

  private get context(): RequestContext { return this.contextOf(); }

  /** The last observed server-minus-device clock offset (MB-7), updated from every Date response header. */
  offsetMs: number | undefined;

  async send<T>(method: string, path: string, options?: {
    body?: unknown;
    operationId?: string;
    clientTime?: string;
    form?: FormData;
    /** W3: an already-encoded body (the web target's serialized multipart) with its Content-Type (boundary included). */
    raw?: { body: Uint8Array; contentType: string };
    retryOn401?: boolean;
    /** R4b (R8-40): extra headers - the device-secret client's X-Device-Id / X-Device-Secret pair. */
    headers?: Record<string, string>;
  }): Promise<ApiResult<T>> {
    if (options?.operationId !== undefined && options.operationId.length > OperationIdMaxLength) {
      log('api.operation_id_refused', { path: pathTemplate(path) });
      throw new OperationIdRefusedError();
    }

    const headers: Record<string, string> = {
      'X-App-Version': this.context.appVersion,
      'X-Client-Platform': this.context.platform,
    };
    const access = this.tokens.access();
    if (access) headers.Authorization = `Bearer ${access}`;
    if (this.context.deviceId) headers['X-Device-Id'] = this.context.deviceId;
    if (options?.operationId) headers['X-Client-Operation-Id'] = options.operationId;
    if (options?.clientTime) headers['X-Client-Time'] = options.clientTime;
    const offset = this.offsetMs ?? this.context.clockOffsetMs;
    if (offset !== undefined) headers['X-Client-Clock-Offset-Ms'] = String(Math.trunc(offset));
    if (options?.headers !== undefined) Object.assign(headers, options.headers);
    let body: BodyInit | undefined;
    if (options?.raw) {
      headers['Content-Type'] = options.raw.contentType;
      body = options.raw.body as unknown as BodyInit;
    } else if (options?.form) body = options.form as unknown as BodyInit;
    else if (options?.body !== undefined) {
      headers['Content-Type'] = 'application/json';
      body = JSON.stringify(options.body);
    }

    let res: Response;
    // R2 (MOB-25-R8-AC3): a link that never answers is a NETWORK failure after 15 s - the op stays queued and the
    // UI is never frozen behind a hung request. The controller is optional so test fetch fakes stay untouched.
    const aborter = typeof AbortController === 'function' ? new AbortController() : undefined;
    const cutoff = aborter !== undefined ? setTimeout(() => aborter.abort(), 15_000) : undefined;
    try {
      // W1 live finding: a browser's fetch must be called unbound - this.fetchImpl(...) passes the client as `this` and
      // window.fetch throws "Illegal invocation", so the web target sent NO request at all (only the live run showed it)
      const doFetch = this.fetchImpl;
      res = await doFetch(this.base + path, { method, headers, body, signal: aborter?.signal });
    } catch (e) {
      log('api.network_error', { path: pathTemplate(path) });
      const name = e instanceof Error ? e.name : 'fetch_failed';
      return { kind: 'network', error: name === 'AbortError' ? 'timeout' : name };
    } finally {
      if (cutoff !== undefined) clearTimeout(cutoff);
    }

    if (!res || typeof res.text !== 'function') {
      // a fetch that resolves to nothing usable is connectivity-class, never a server answer
      log('api.network_error', { path: pathTemplate(path) });
      return { kind: 'network', error: 'no_response' };
    }

    const serverDate = res.headers.get('Date') ?? undefined;
    if (serverDate) {
      const server = Date.parse(serverDate);
      if (!Number.isNaN(server)) {
        this.offsetMs = server - Date.now();
        serverClock.note(Math.floor(server / 1000)); // fix 3 #5: the grant's rollback bound feeds from every answer
      }
    }

    if (res.status === 401 && (options?.retryOn401 ?? true)) {
      const renewed = await this.tokens.refresh();
      // review fix R1b-2: an unreachable refresh is a NETWORK outcome, never the server's 401 (the queue retries, F6)
      if (renewed === 'unreachable') return { kind: 'network', error: 'refresh_unreachable' };
      if (renewed) return this.send(method, path, { ...options, retryOn401: false });
    }

    const text = await res.text();
    const contentType = res.headers.get('Content-Type') ?? '';
    // a captive portal answering HTML is a network failure, never a server answer (F6)
    if (!contentType.includes('json') && text.trimStart().startsWith('<')) {
      log('api.captive_portal', { path: pathTemplate(path) });
      return { kind: 'network', error: 'captive_portal' };
    }

    const parsed = text.length > 0 ? safeJson(text) : null;
    if (res.ok) {
      return {
        kind: 'ok',
        status: res.status,
        body: parsed as T,
        replayed: res.headers.get('Idempotent-Replayed') === 'true',
        serverDate,
      };
    }

    const problem: Problem = parsed && typeof parsed === 'object'
      ? { status: res.status, ...(parsed as object) }
      : { status: res.status };
    log('api.problem', { path: pathTemplate(path), status: res.status, code: problem.code ?? problem.type });
    const retryAfter = retryAfterSeconds(res.headers.get('Retry-After'));
    return retryAfter !== undefined
      ? { kind: 'problem', status: res.status, problem, replayed: false, retryAfterSeconds: retryAfter }
      : { kind: 'problem', status: res.status, problem, replayed: false };
  }

  get<T>(path: string) { return this.send<T>('GET', path); }
  post<T>(path: string, body?: unknown, operationId?: string, clientTime?: string) {
    return this.send<T>('POST', path, { body, operationId, clientTime });
  }
  put<T>(path: string, body?: unknown, operationId?: string) { return this.send<T>('PUT', path, { body, operationId }); }
}

function safeJson(text: string): unknown {
  try { return JSON.parse(text); } catch { return null; }
}

/** ids out of logged paths: /work-orders/0192..../time -> /work-orders/{id}/time */
export function pathTemplate(path: string): string {
  return path.replace(/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/gi, '{id}').split('?')[0];
}
