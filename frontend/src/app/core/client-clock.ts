import { HttpErrorResponse, HttpInterceptorFn, HttpResponse } from '@angular/common/http';
import { tap } from 'rxjs';

/**
 * Run 15 R3 (REC-41, spec 4.8): the device time on signing calls. The server's time of record is the database clock; the web client adds
 * X-Client-Time (the device time, ISO) and X-Client-Clock-Offset-Ms (device time minus the Date header of the last answer) to the signing
 * POSTs only, as evidence. The routes are ONE list (pinned by a unit test); the interceptor is registered once in app.config, so Api and
 * OpApi both carry the headers.
 */
export const CLIENT_TIME_HEADER = 'X-Client-Time';
export const CLIENT_OFFSET_HEADER = 'X-Client-Clock-Offset-Ms';

/**
 * The signing routes (POST, path under /api/v1): pack record, work order signing and closeout, certifications, permit slots. Run 15 G4 (OR37-4):
 * every backend POST that runs a signing ceremony (traced from SignatureService, RecordSignatureService, RecordSigningCore, CertificationService,
 * PermitSigning, PackAddendumSigning and ProcedureHeaders.SignRevisionAsync to the endpoint maps) is listed: the remote impairment signature
 * (under /healthcare), a signed pack record addendum, the driver's DVIR post and the DVIR review, and a document revision approval (which signs
 * a procedure header revision).
 */
export const SIGNING_ROUTE_PATTERNS: readonly string[] = [
  '^/pack-records/[^/]+/sign$',
  '^/pack-records/[^/]+/signatures$',
  '^/signatures$',
  '^/work-orders/[^/]+/closeout$',
  '^/work-orders/[^/]+/verify$',
  '^/work-orders/[^/]+/verify-remote$',
  '^/work-orders/[^/]+/return-to-service$',
  '^/work-orders/[^/]+/addenda$',
  '^/work-orders/[^/]+/correction-requests/[^/]+/file$',
  '^/certifications$',
  '^/fleet/dvir/[^/]+/certifications$',
  '^/permits/[^/]+/slots/[^/]+/sign$',
  '^/healthcare/impairments/[^/]+/sign-remote$',
  '^/pack-records/[^/]+/addenda$',
  '^/fleet/dvir$',
  '^/fleet/dvir/[^/]+/reviews$',
  '^/documents/[^/]+/revisions/[^/]+/approve$',
];
const SIGNING = SIGNING_ROUTE_PATTERNS.map((p) => new RegExp(p));

/** True for a POST to one of the signing routes (the URL may carry the /api/v1 base, an origin and a query). */
export function isSigningRoute(method: string, url: string): boolean {
  if (method.toUpperCase() !== 'POST') return false;
  let path = url.split('?')[0].split('#')[0];
  path = path.replace(/^[a-z]+:\/\/[^/]+/i, '');
  path = path.replace(/^\/api\/v1(?=\/)/, '');
  return SIGNING.some((r) => r.test(path));
}

let serverDateMs: number | null = null;
let seenAtMs: number | null = null;

/** Notes the Date header of an answer (the offset is measured against the last one). */
export function noteServerDate(value: string | null | undefined, nowMs = Date.now()): void {
  const at = value ? Date.parse(value) : NaN;
  if (Number.isNaN(at)) return;
  serverDateMs = at;
  seenAtMs = nowMs;
}

/** Forgets the last Date header (tests). */
export function resetServerDate(): void {
  serverDateMs = null;
  seenAtMs = null;
}

/**
 * The two headers of a signing call: the device time now, and the offset in milliseconds (the device time when the last answer came minus
 * that answer's Date header; left out until an answer with a Date header has been seen).
 */
export function clientClockHeaders(nowMs = Date.now()): Record<string, string> {
  const h: Record<string, string> = { [CLIENT_TIME_HEADER]: new Date(nowMs).toISOString() };
  if (serverDateMs !== null && seenAtMs !== null) h[CLIENT_OFFSET_HEADER] = String(Math.round(seenAtMs - serverDateMs));
  return h;
}

/** Adds the headers to the signing POSTs and notes the Date header of every answer (success or failure). */
export const clientClockInterceptor: HttpInterceptorFn = (req, next) => {
  const out = isSigningRoute(req.method, req.url) ? req.clone({ setHeaders: clientClockHeaders() }) : req;
  return next(out).pipe(tap({
    next: (ev) => { if (ev instanceof HttpResponse) noteServerDate(ev.headers.get('Date')); },
    error: (e: unknown) => { if (e instanceof HttpErrorResponse) noteServerDate(e.headers?.get('Date')); },
  }));
};
