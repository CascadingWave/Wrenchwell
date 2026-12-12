// Run 8 R5a MR8-22-AC1 as narrowed by K8-67(4) (r5Contract S5): the deep-link ALLOW-LIST. Only the work-order detail
// by UUID and the entry routes (sign-in, unlock, the root) are reachable from outside; a link only NAVIGATES - no query,
// no sub-route, no action is ever carried. Everything else lands on the not-found screen. A locked app (or no session)
// never opens the work order now: the target is HELD and answered once after unlock. The lock itself is the root
// layout's guard (K8-69 8) - this table is not the lock.
export const NotFoundHref = '/+not-found';

const Scheme = 'wrenchwell';
const Uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const EntryRoutes = new Set(['sign-in', 'unlock']);

let pending: string | null = null;

/** The path part of an incoming URL, or null when the URL is not ours. */
function pathOf(url: string): string | null {
  const raw = url.trim();
  if (raw.length === 0) return null;
  if (raw.startsWith('/')) return raw;
  const m = /^([a-z][a-z0-9+.-]*):\/\/(.*)$/i.exec(raw);
  if (m === null || m[1].toLowerCase() !== Scheme) return null;
  return '/' + m[2];
}

/** Maps an incoming link to the href to open; holds a work-order target while the app is locked. */
export function routeDeepLink(url: string, o: { locked: boolean }): string {
  const path = pathOf(typeof url === 'string' ? url : '');
  if (path === null) return NotFoundHref;
  const withoutQuery = path.split(/[?#]/)[0];
  const segments = withoutQuery.split('/').filter(s => s.length > 0);

  if (segments.length === 0) return '/';
  if (segments.length === 1 && EntryRoutes.has(segments[0])) return `/${segments[0]}`;
  if (segments.length === 2 && segments[0] === 'wo' && Uuid.test(segments[1])) {
    const href = `/wo/${segments[1].toLowerCase()}`;
    if (o.locked) {
      pending = href; // opened only after unlock - the entry path decides unlock or sign-in
      return '/';
    }

    return href;
  }

  return NotFoundHref;
}

/** The held work-order link, answered ONCE (then null). */
export function takePendingLink(): string | null {
  const href = pending;
  pending = null;
  return href;
}

/**
 * K8-82 a9: where a finished sign-in goes. With a PIN: the held link (taken, so it is spent) or my day. Without a PIN
 * the PIN is enrolled first and the held link is DROPPED - it is never opened later.
 */
export function afterSignInHref(hasPin: boolean): string {
  const held = takePendingLink();
  return hasPin ? held ?? '/my-day' : '/pin-setup';
}
