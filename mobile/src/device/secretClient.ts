// Run 8 R4b R8-40 / DS2 (r4Contract Q4): the device-secret client. The quarantine intake and the wipe status poll
// authenticate with X-Device-Id (the device ROW id) + X-Device-Secret (keystore 'ww.device.secret') ONLY - never the
// bearer, even while one is live, and never a refresh - to the same licensee ApiBase as the session client.
import { ApiClient, type ApiResult } from '../api/client';
import { ApiBase, deviceRowIdAsync, guardedFetch, keystoreGetAsync, requestContext } from '../auth/session';

const DeviceSecretKey = 'ww.device.secret';

export async function deviceSecretSendAsync<T = unknown>(method: string, path: string, body?: unknown): Promise<ApiResult<T>> {
  const [deviceId, secret] = await Promise.all([deviceRowIdAsync(), keystoreGetAsync(DeviceSecretKey)]);
  if (!secret || !deviceId) {
    // nothing to authenticate with: answered like the server would, nothing is sent
    return { kind: 'problem', status: 401, problem: { status: 401, code: 'no_device_secret' }, replayed: false };
  }

  // a bare client per call: NO bearer (access always null) and NO refresh; the context carries the device row id
  const bare = new ApiClient(
    ApiBase,
    () => ({ ...requestContext(), deviceId }),
    { access: () => null, refresh: async () => null },
    guardedFetch(),
  );
  return bare.send<T>(method, path, {
    body,
    retryOn401: false,
    headers: { 'X-Device-Id': deviceId, 'X-Device-Secret': secret },
  });
}
