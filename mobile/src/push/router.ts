// Run 8 R4b MOB-14-AC2/AC3 / R8-48 / R8-45 (r4Contract Q2): the notification router. A push is a HINT: only the
// opaque notification id (a UUID) is read - text, url, route, deep link and screen in the payload are ignored, so a
// forged push can never steer the app. A locked app shows the lock screen first and opens the detail only after
// unlock; the detail itself is fetched over the authenticated API by that id. The app icon badge is never set.
export type Href = string | { pathname: string; params: Record<string, string> };

const Uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** The payload's notificationId when it is a UUID, else null. Accepts a NotificationResponse or a Notification. */
export function notificationIdOf(notificationOrResponse: unknown): string | null {
  if (notificationOrResponse === null || typeof notificationOrResponse !== 'object') return null;
  const asResponse = (notificationOrResponse as { notification?: unknown }).notification;
  const notification = (asResponse !== undefined ? asResponse : notificationOrResponse) as
    { request?: { content?: { data?: unknown } } } | null;
  const data = notification?.request?.content?.data;
  if (data === null || typeof data !== 'object') return null;
  const id = (data as { notificationId?: unknown }).notificationId;
  return isNotificationId(id) ? id : null;
}

export function isNotificationId(value: unknown): value is string {
  return typeof value === 'string' && Uuid.test(value);
}

export function detailHref(id: string): Href {
  return { pathname: '/notifications/[id]', params: { id } };
}

export function createNotificationRouter(o: { isLocked: () => boolean; navigate: (href: Href) => void }): {
  handle(response: unknown): void;
  unlocked(): void;
} {
  let pending: string | null = null; // only the LATEST id waits for the unlock, and opens once

  return {
    handle(response) {
      const id = notificationIdOf(response);
      if (id === null) return; // no usable id: nothing from the payload is ever a destination
      if (o.isLocked()) {
        pending = id;
        o.navigate('/unlock');
        return;
      }

      pending = null;
      o.navigate(detailHref(id));
    },

    unlocked() {
      if (pending === null) return;
      const id = pending;
      pending = null;
      o.navigate(detailHref(id));
    },
  };
}

/** The expo-notifications foreground handler result: shown in the app, never a badge count (R8-45). */
export function foregroundBehavior(): { shouldSetBadge: boolean; shouldShowBanner: boolean; shouldShowList: boolean; shouldPlaySound: boolean } {
  return { shouldSetBadge: false, shouldShowBanner: true, shouldShowList: true, shouldPlaySound: true };
}

// ------------------------------------------------------------------ the running app's ONE router
let appRouter: ReturnType<typeof createNotificationRouter> | null = null;

/** The root layout installs the app's router; the unlock screen calls unlocked() after a successful unlock. */
export function installAppNotificationRouter(r: ReturnType<typeof createNotificationRouter> | null): void {
  appRouter = r;
}

export function appNotificationRouter(): ReturnType<typeof createNotificationRouter> | null {
  return appRouter;
}
