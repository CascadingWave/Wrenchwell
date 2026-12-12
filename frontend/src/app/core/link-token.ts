/**
 * C-16 (decision D8): one-time links carry their token in the URL fragment (/invitation#<org>.<token>,
 * /password-reset#<org>.<token>, /operator/sign-in#setup=<token>); links issued before Run 2 carry it in the path (or,
 * for operator setup, the query). The page takes it with this helper, keeps it in component memory only, cleans the
 * address bar before any request and sends it in a POST body. The token is never written to any storage.
 */
export function takeLinkToken(opts: { hash: string; pathToken: string | null; queryToken?: string | null; prefix?: string }): string | null {
  let h = (opts.hash ?? '').replace(/^#/, '');
  if (opts.prefix) h = h.startsWith(opts.prefix) ? h.slice(opts.prefix.length) : '';
  if (h) {
    // RF1-03: a malformed fragment (for example a trailing %) is no token; never throw, so the caller cleans the address.
    // CO-R7-18 rows 5, 6: a malformed or blank (whitespace-only) fragment no longer hides a path or query token: fall through
    let decoded = '';
    try {
      decoded = decodeURIComponent(h).trim();
    } catch {
      decoded = '';
    }
    if (decoded) return decoded;
  }
  if (opts.pathToken) return opts.pathToken;
  if (opts.queryToken) return opts.queryToken;
  return null;
}

/** The current fragment, or '' outside a browser. */
export function currentHash(): string {
  return typeof window === 'undefined' ? '' : window.location.hash;
}

/** True when the address carries a fragment token (used by the route that chooses the reset completion page). */
export function hasHashToken(): boolean {
  return currentHash().replace(/^#/, '').length > 0;
}

/**
 * Removes the token from the address bar before any request: through Angular's Location (router state) and directly
 * on the browser history, so neither the fragment nor an old path token stays in the address or the history entry.
 */
export function cleanAddress(location: { replaceState(path: string): void }, path: string): void {
  location.replaceState(path);
  if (typeof window !== 'undefined' && window.history && window.location.pathname + window.location.search + window.location.hash !== path) {
    window.history.replaceState(window.history.state, '', path);
  }
}

/**
 * C-16: a page opened from an emailed link has made no API call yet, so the XSRF-TOKEN cookie the first POST must echo
 * is missing; one GET /auth/xsrf sets it. Nothing is sent when the cookie is already there.
 */
export async function primeXsrf(api: { get<T>(path: string): Promise<T> }): Promise<void> {
  if (typeof document !== 'undefined' && /(?:^|;\s*)XSRF-TOKEN=/.test(document.cookie)) return;
  await api.get('/auth/xsrf').catch(() => undefined);
}
