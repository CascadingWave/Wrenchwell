// Run 8 R5a MR8-22 / K8-67(4): expo-router's native entry for EVERY incoming URL (a link tapped in another app, a
// launch URL). It delegates to the allow-list (../domain/deepLink): a locked app, or one with no session, counts as
// locked - the work order is held for the unlock. Routing never makes a request and never triggers an action.
// (The web target has no native intent: the root layout's lock guard covers a direct web load, K8-69 8.)
import { appLock } from '../auth/appLock';
import { hasAccess } from '../auth/session';
import { NotFoundHref, routeDeepLink } from '../domain/deepLink';

export function redirectSystemPath({ path }: { path: string; initial: boolean }): string {
  try {
    // a development build's own launcher URL (expo-development-client) is not a deep link; release builds never see it
    if (__DEV__ && /^exp(\+[a-z0-9.-]+)?:\/\//i.test(path)) return path;
    const locked = appLock().locked() || !hasAccess();
    return routeDeepLink(path, { locked });
  } catch {
    return NotFoundHref; // anything unexpected fails closed
  }
}
