// Run 8 R4b MOB-14 / R8-46 / K8-63(2,3) (r4Contract Q1): push registration with the LICENSEE server only. The
// provider is the organization's in-force GET /api/v1/mobile/config `pushProvider` (null = push off: nothing is asked
// and nothing is sent) - no build variable decides it. The token source follows the provider: expo ->
// getExpoPushTokenAsync (the licensee chose Expo's relay); fcm_apns / cw_relay -> getDevicePushTokenAsync (no Expo host
// is ever contacted); fake -> NO OS token at all (a local fake token, dev/test only). Every call rides the session
// client (the licensee ApiBase). The answered registration id is kept in the keystore so a sign-out after a restart
// still unregisters it.
import { client, deviceRowIdAsync, installIdAsync, keystoreDeleteAsync, keystoreGetAsync, keystoreSetAsync, requestContext } from '../auth/session';
import { log } from '../diag/log';

export type PushProvider = 'expo' | 'fcm_apns' | 'cw_relay' | 'fake';
export type RegisterOutcome = { status: 'registered'; registrationId: string } | { status: 'denied' | 'not_requested' | 'failed' };

const Providers: readonly PushProvider[] = ['expo', 'fcm_apns', 'cw_relay', 'fake'];
const RegistrationKey = 'ww.push.registration';

// the last token this install registered, so a token listener re-registers only on a CHANGE
let lastToken: string | null = null;
let lastProvider: PushProvider | null = null;

function notifications(): typeof import('expo-notifications') {
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  return require('expo-notifications');
}

/** K8-63(2): the organization's in-force provider from GET /api/v1/mobile/config; null = push off (or unreadable). */
export async function configuredProviderAsync(): Promise<PushProvider | null> {
  const res = await client().get<{ pushProvider?: string | null }>('/api/v1/mobile/config');
  if (res.kind !== 'ok' || res.body === null || typeof res.body !== 'object') return null;
  const p = res.body.pushProvider;
  return typeof p === 'string' && (Providers as readonly string[]).includes(p) ? (p as PushProvider) : null;
}

async function permissionGrantedAsync(): Promise<boolean> {
  const N = notifications();
  const current = await N.getPermissionsAsync();
  if (current.granted) return true;
  const asked = await N.requestPermissionsAsync();
  return asked.granted;
}

/** K8-63(3): the token source per provider. */
async function tokenForAsync(provider: PushProvider): Promise<string | null> {
  if (provider === 'fake') return `fake-${await installIdAsync()}`; // dev/test only: no OS token API is touched
  const N = notifications();
  const token = provider === 'expo' ? await N.getExpoPushTokenAsync() : await N.getDevicePushTokenAsync();
  const data = (token as { data?: unknown }).data;
  return typeof data === 'string' && data.length > 0 ? data : null;
}

async function postRegistrationAsync(provider: PushProvider, token: string): Promise<RegisterOutcome> {
  const deviceId = await deviceRowIdAsync();
  if (!deviceId) return { status: 'failed' }; // the device row is not known yet: the next sign-in registers
  const res = await client().post<{ id?: string }>('/api/v1/mobile/push/registrations', {
    deviceId, provider, token, platform: requestContext().platform,
  });
  const id = res.kind === 'ok' ? res.body?.id : undefined;
  if (typeof id !== 'string' || id.length === 0) {
    log('push.registration_failed', { status: res.kind === 'problem' ? res.status : 0 });
    return { status: 'failed' };
  }

  await keystoreSetAsync(RegistrationKey, id);
  lastToken = token;
  lastProvider = provider;
  return { status: 'registered', registrationId: id };
}

/** MOB-14-AC1: ask permission, get the provider's token and register it with the licensee server. */
export async function registerPushAsync(o?: { provider?: PushProvider }): Promise<RegisterOutcome> {
  try {
    const provider = o?.provider ?? await configuredProviderAsync();
    if (provider === null) return { status: 'not_requested' }; // the organization has push off: nothing asked or sent
    if (provider !== 'fake' && !(await permissionGrantedAsync())) return { status: 'denied' };
    const token = await tokenForAsync(provider);
    if (token === null) return { status: 'failed' };
    return await postRegistrationAsync(provider, token);
  } catch {
    log('push.registration_failed', { reason: 'exception' });
    return { status: 'failed' };
  }
}

/** A CHANGED OS token re-registers (POST again with the new token); the same token posts nothing. */
export function watchPushToken(o?: { provider?: PushProvider }): () => void {
  const provider = o?.provider ?? lastProvider;
  if (provider === null || provider === 'fake') return () => undefined; // nothing from the OS to follow
  const sub = notifications().addPushTokenListener(token => {
    const data = (token as { data?: unknown }).data;
    if (typeof data !== 'string' || data.length === 0 || data === lastToken) return;
    void postRegistrationAsync(provider, data).catch(() => undefined);
  });
  return () => sub.remove();
}

/**
 * POST /api/v1/mobile/push/registrations/{id}/unregister of the stored id (sign-out, before the bearer ends).
 * K8-124 (PLT-23 AC2: no API route deletes anything): was DELETE /api/v1/mobile/push/registrations/{id}.
 */
export async function unregisterPushAsync(): Promise<void> {
  const id = await keystoreGetAsync(RegistrationKey);
  if (!id) return;
  const res = await client().send('POST', `/api/v1/mobile/push/registrations/${encodeURIComponent(id)}/unregister`);
  if (res.kind === 'ok' || (res.kind === 'problem' && res.status === 404)) {
    await keystoreDeleteAsync(RegistrationKey);
    lastToken = null;
    lastProvider = null;
    return;
  }

  log('push.unregister_failed', { status: res.kind === 'problem' ? res.status : 0 }); // the server also invalidates it at sign-out (K8-61 7)
}

/**
 * W6-I (K8-116 (6), MOB-14-AC1): the person's push switch. The running app installs the handler (the root layout: register
 * on, unregister off); the push preferences screen calls setPushOptInAsync after a successful Save. No handler (a screen
 * rendered alone in a test) does nothing.
 */
let optInHandler: ((on: boolean) => Promise<void>) | null = null;

export function setPushOptInHandler(handler: ((on: boolean) => Promise<void>) | null): void {
  optInHandler = handler;
}

export async function setPushOptInAsync(on: boolean): Promise<void> {
  try {
    await optInHandler?.(on);
  } catch {
    log('push.opt_in_failed');
  }
}
