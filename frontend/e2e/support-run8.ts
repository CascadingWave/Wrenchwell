import { randomUUID } from 'node:crypto';
import { existsSync, readFileSync } from 'node:fs';
import { APIRequestContext, Page, expect, request, test } from '@playwright/test';
import { devPassword, freshCode, stateFile } from './support';
import { apiJson } from './support-r2a';

// Run 8 R4b E2E support (QA): the device administration screens on the live Developer stack (trigger spec section 4: web 4430 proxied to
// API 5422; WW_E2E_BASE_URL names it). Reachability gate, exactly as R3b's phone project does it: when the static build is not served (or the
// E2E environment is incomplete) every spec SKIPS WITH THE REASON - never a green fake; when it is served the specs RUN and stay red until the
// R4b screens exist. A device is registered through the REAL mobile API (sign-in + MFA + POST /mobile/devices + PUT with an unsynced count)
// as the seeded technician, so the registry shows a device made by the product, not by SQL. All data synthetic.

export const TECH = { email: 'ops@x.test', name: 'Toni Tech' };
export const APP_VERSION = '99.0.0'; // never below an organization minimum (426 app_update_required otherwise)

/** Skips with the reason when the static build is not served or the E2E environment is incomplete. */
export async function skipUnlessServedAsync(): Promise<void> {
  const base = process.env['WW_E2E_BASE_URL'] ?? '';
  let up = false;
  try {
    const res = await fetch(`${base}/healthz`, { signal: AbortSignal.timeout(2_000) });
    up = res.ok;
  } catch {
    up = false;
  }
  test.skip(!up, `the production build is not served on ${base || '(WW_E2E_BASE_URL unset)'} - run the Developer stack (web 4430, API 5422): ` +
    'npx ng build, then node scripts/serve-static.mjs --port 4430 --api http://127.0.0.1:5422');
  const missing = ['WW_E2E_PASSWORD_FILE', 'WW_E2E_STATE_DIR'].filter((k) => !process.env[k]);
  test.skip(missing.length > 0, `${missing.join(', ')} not set (the runtime-validation stack exports them)`);
  test.skip(!existsSync(stateFile('acme', TECH.email)), `no stored authenticator key for ${TECH.email} in WW_E2E_STATE_DIR (an earlier run enrols it)`);
}

export type DeviceRow = { id: string; kind: string; userName: string; deviceName: string | null; platform: string | null; appVersion: string | null;
  mode: string | null; status: string; unsyncedCount: number | null; stale: boolean };
export type DeviceDetail = { row: DeviceRow; revokedAt: string | null; revokedReason: string | null; wipeRequestedAt: string | null; rowVersion: number };
export type Settings = { horizonDays: number; storageLimitMb: number; offlineSignInHours: number; autoLockSeconds: number; workstationIdleMinutes: number;
  finalSyncWindowSeconds: number; accessMinutes: number };

export type Registered = { id: string; name: string; api: APIRequestContext; bearer: string };

const headers = (bearer?: string) => ({ 'X-App-Version': APP_VERSION, 'X-Client-Platform': 'android', ...(bearer ? { Authorization: `Bearer ${bearer}` } : {}) });

/**
 * Registers a native device as the technician through the mobile API (no cookie: a fresh request context) and reports `unsynced` entries
 * waiting, so the registry row carries a real unsynced count. `waitPage` only paces the authenticator step (support.freshCode).
 */
export async function registerDevice(waitPage: Page, name: string, unsynced: number): Promise<Registered> {
  const api = await request.newContext({ baseURL: test.info().project.use.baseURL });
  const device = { installId: randomUUID(), platform: 'android', deviceName: name, osVersion: '15', appVersion: APP_VERSION, build: '1' };
  const signIn = await api.post('/api/v1/mobile/auth/sign-in', { data: { organization: 'acme', email: TECH.email, password: devPassword(), device }, headers: headers() });
  expect(signIn.status(), await signIn.text()).toBe(200);
  let body = (await signIn.json()) as { status: string; ticket?: string; tokens?: { accessToken: string; deviceId: string } };
  if (body.status === 'mfa_required') {
    const file = stateFile('acme', TECH.email);
    const code = await freshCode(waitPage, file, readFileSync(file, 'utf8').trim());
    const mfa = await api.post('/api/v1/mobile/auth/mfa/verify', { data: { ticket: body.ticket, code, recoveryCode: null, device }, headers: headers() });
    expect(mfa.status(), await mfa.text()).toBe(200);
    body = await mfa.json();
  }
  expect(body.status, JSON.stringify(body)).toBe('signed_in');
  const bearer = body.tokens!.accessToken;
  const id = body.tokens!.deviceId;
  const reg = await api.post('/api/v1/mobile/devices', { data: { device }, headers: headers(bearer) });
  expect(reg.status(), await reg.text()).toBe(200);
  const report = await api.put(`/api/v1/mobile/devices/${id}`, { data: { deviceName: name, osVersion: '15', appVersion: APP_VERSION, build: '1', unsyncedCount: unsynced }, headers: headers(bearer) });
  expect(report.status(), await report.text()).toBe(204);
  return { id, name, api, bearer };
}

/** Out-of-band reads (API truth) with the administrator's session. */
export async function device(admin: Page, id: string): Promise<DeviceDetail> {
  const r = await apiJson<DeviceDetail>(admin, 'GET', `/api/v1/devices/${id}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

export async function settingsNow(admin: Page): Promise<Settings> {
  const r = await apiJson<Settings>(admin, 'GET', '/api/v1/devices/settings');
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

/** Revokes every still-active E2E device of this round (teardown and pre-clean: the personal device cap must never be reached). */
export async function revokeLeftovers(admin: Page, prefix: string): Promise<void> {
  const list = await apiJson<{ items: DeviceRow[] }>(admin, 'GET', '/api/v1/devices?kind=native&status=active&pageSize=200');
  for (const d of list.body.items.filter((x) => (x.deviceName ?? '').startsWith(prefix))) {
    await apiJson(admin, 'POST', `/api/v1/devices/${d.id}/revoke`, { reason: 'E2E Run 8 R4b teardown' });
  }
}
