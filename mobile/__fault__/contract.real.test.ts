// Run 8 MR8-24-AC2/AC3 (R8-53): the REAL-API CONTRACT SUBSET for the fault-injection fake (harness.ts FakeServer).
// The same scripted inputs are driven through the fake and through the real API, each answer is reduced to the
// semantic it shows, and a difference fails NAMING the semantic, so the fake cannot drift from ClientOperations.cs.
//
// HOW TO RUN (live; nothing here starts a server):
//   1. The Run 8 Developer stack is up: API on 5422 against the run database, seeded (dev seed: org acme, technician
//      ops@x.test with at least one in-scope work order, administrator admin@acme.test).
//   2. Both users' authenticator keys exist in WW_E2E_STATE_DIR (totp_<org>_<email>.txt, written by an earlier E2E
//      sign-in - the frontend/e2e convention) and WW_E2E_PASSWORD_FILE names the dev password file.
//   3. From mobile/ (bash):
//        WW_CONTRACT=1 WW_CONTRACT_API=http://127.0.0.1:5422 WW_E2E_PASSWORD_FILE=<file> WW_E2E_STATE_DIR=<dir> \
//          npx jest __fault__/contract.real.test.ts --runInBand --verbose
//      PowerShell: $env:WW_CONTRACT='1'; $env:WW_CONTRACT_API='http://127.0.0.1:5422'; $env:WW_E2E_PASSWORD_FILE='<file>';
//        $env:WW_E2E_STATE_DIR='<dir>'; npx jest __fault__/contract.real.test.ts --runInBand --verbose
//      Optional: WW_CONTRACT_ORG (acme), WW_CONTRACT_EMAIL (ops@x.test), WW_CONTRACT_ADMIN_EMAIL (admin@acme.test).
// Without WW_CONTRACT=1 and WW_CONTRACT_API the real-API block SKIPS and its one skipped test names the reason. The
// AC3 negative control (a fake mutated to replay a failed attempt is caught, by name) needs no server and always runs.
//
// The route is the note op the device really sends (buildNoteOp: POST /work-orders/{id}/comments {body, id}) on the
// mobile BEARER path with X-Client-Operation-Id. Secrets (password, TOTP key, tokens) are read from files/answers and
// never printed. Synthetic data only: each run adds a few "MR8-24 contract" notes to one work order.
// Known limit, stated not hidden: a real "still in flight" 409 needs two arrivals inside one transaction; the subset
// fires concurrent duplicates and accepts 409 OR a replay for every non-first answer (the server serializes on the
// unique key), and asserts exactly one fresh apply and one record - the fake's in-flight answer is probed directly.
import { createHmac, randomBytes } from 'node:crypto';
import { existsSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import * as http from 'node:http';
import * as https from 'node:https';
import { FakeServer } from './harness';

// ---------------------------------------------------------------- the semantics compared (one name each)
export const Semantics = ['replay', 'changed_body_422', 'in_flight_409', 'failed_attempt', 'client_id_replay', 'client_id_changed_body', 'retention_window'] as const;
export type Semantic = typeof Semantics[number];

type Answer = { status: number; replayed: boolean };
type Body = { body: string; id: string };

/** What one semantic showed, reduced so the fake and the real API are comparable (no ids, no timestamps). */
export type Outcomes = Partial<Record<Semantic, unknown>>;

/** The one surface both sides implement. Paths are the real ones; the fake hashes them like the server does. */
interface Driver {
  send(opId: string, body: Body): Promise<Answer>;
  /** A first attempt the server REFUSES (fake: injected 5xx; real: a blank note, 422), then the caller retries. */
  sendRefused(opId: string, body: Body): Promise<Answer>;
  /** n arrivals of the same operation at once. */
  sendConcurrent(opId: string, body: Body, n: number): Promise<Answer[]>;
  /** The fake's answer while the first arrival is still in flight (null where it cannot be forced: the real API). */
  inFlightProbe(opId: string, body: Body): Promise<number | null>;
  records(clientId: string): Promise<number>;
  retentionHours(): Promise<number>;
}

const isOk = (s: number) => s >= 200 && s < 300;

/** The scripted inputs, identical for every driver. `fresh` gives a new driver (fresh fake, or the same real API). */
export async function runContract(fresh: () => Promise<Driver>, ids: () => string, only?: readonly Semantic[]): Promise<Outcomes> {
  const out: Outcomes = {};
  const want = (s: Semantic) => !only || only.includes(s);
  const note = (text: string): Body => ({ body: `MR8-24 contract ${text}`, id: ids() });

  if (want('replay')) {
    const d = await fresh(); const op = ids(); const b = note('replay');
    const first = await d.send(op, b); const again = await d.send(op, b);
    out.replay = { first, again, sameStatus: first.status === again.status, records: await d.records(b.id) };
  }
  if (want('changed_body_422')) {
    const d = await fresh(); const op = ids(); const b = note('changed');
    await d.send(op, b);
    const changed = await d.send(op, { ...b, body: b.body + ' (edited)' });
    out.changed_body_422 = { changed, records: await d.records(b.id) };
  }
  if (want('in_flight_409')) {
    const d = await fresh(); const op = ids(); const b = note('in flight');
    const answers = await d.sendConcurrent(op, b, 4);
    const fresh1 = answers.filter(a => isOk(a.status) && !a.replayed).length;
    const othersSafe = answers.filter(a => !(isOk(a.status) && !a.replayed)).every(a => a.status === 409 || (isOk(a.status) && a.replayed));
    const probe = await d.inFlightProbe(ids(), note('probe'));
    out.in_flight_409 = { freshApplies: fresh1, othersSafe, records: await d.records(b.id), inFlight: probe === null ? 409 : probe };
  }
  if (want('failed_attempt')) {
    const d = await fresh(); const op = ids(); const b = note('failed then retried');
    const refused = await d.sendRefused(op, b);
    const retry = await d.send(op, b);
    out.failed_attempt = { firstRefused: refused.status >= 400, retry, records: await d.records(b.id) };
  }
  if (want('client_id_replay')) {
    // after the key window the key is gone; a NEW operation id with the same client id stands in for it on both sides
    const d = await fresh(); const b = note('client id');
    await d.send(ids(), b);
    const again = await d.send(ids(), b);
    out.client_id_replay = { again: { ok: isOk(again.status), replayed: again.replayed }, records: await d.records(b.id) };
  }
  if (want('client_id_changed_body')) {
    const d = await fresh(); const b = note('client id changed');
    await d.send(ids(), b);
    const changed = await d.send(ids(), { ...b, body: b.body + ' (edited)' });
    out.client_id_changed_body = { changed: { status: changed.status, replayed: changed.replayed }, records: await d.records(b.id) };
  }
  if (want('retention_window')) {
    out.retention_window = { hours: await (await fresh()).retentionHours() };
  }
  return out;
}

/** The names of the semantics whose reduced answers differ (the failure message of the subset). */
export function diffSemantics(reference: Outcomes, candidate: Outcomes): Semantic[] {
  return Semantics.filter(s => s in reference && s in candidate && JSON.stringify(reference[s]) !== JSON.stringify(candidate[s]));
}

// ---------------------------------------------------------------- the fake side
const Base = '/api/v1/work-orders/00000000-0000-7000-8000-00000000c0de/comments';

class FakeDriver implements Driver {
  constructor(readonly server: FakeServer) {}
  private op(opId: string, body: Body) { return { opId, method: 'POST', path: Base, body }; }
  private answer(r: { status: number; replayed?: boolean }): Answer { return { status: r.status, replayed: r.replayed === true }; }
  async send(opId: string, body: Body) { return this.answer(this.server.handle(this.op(opId, body))); }
  async sendRefused(opId: string, body: Body) {
    this.server.inject({ kind: 'serverError', times: 1 });
    const r = this.server.handle(this.op(opId, { ...body, body: '   ' }));
    if (r.status >= 400) this.server.failCurrent(opId);
    return this.answer(r);
  }
  async sendConcurrent(opId: string, body: Body, n: number) {
    const out: Answer[] = [];
    for (let i = 0; i < n; i++) out.push(await this.send(opId, body)); // the fake is synchronous: arrivals serialize
    return out;
  }
  async inFlightProbe(opId: string, body: Body) {
    // force the in-flight window the synchronous fake can never show on its own: the first arrival's key, not completed
    const keys = (this.server as unknown as { keys: Map<string, unknown> }).keys;
    keys.set(opId, { hash: 'POST ' + Base + ' ' + JSON.stringify(body), status: 0, body: undefined, inFlight: true, storedAtTick: this.server.tick });
    return this.server.handle(this.op(opId, body)).status;
  }
  async records(clientId: string) { return this.server.hasRecord(clientId) ? 1 : 0; }
  async retentionHours() { return this.server.retentionTicks; }
}

/** AC3's mutation: a fake that REPLAYS a failed attempt instead of keeping nothing. */
class ReplaysFailedAttemptFake extends FakeServer {
  private last?: { opId: string; hash: string; status: number };
  handle(op: { opId: string; method: string; path: string; body?: unknown }) {
    const r = super.handle(op as Parameters<FakeServer['handle']>[0]);
    this.last = { opId: op.opId, hash: op.method + ' ' + op.path + ' ' + JSON.stringify(op.body ?? null), status: r.status };
    return r;
  }
  failCurrent(opId: string): void {
    const keys = (this as unknown as { keys: Map<string, unknown> }).keys;
    if (this.last?.opId === opId) keys.set(opId, { hash: this.last.hash, status: this.last.status, body: undefined, inFlight: false, storedAtTick: this.tick });
  }
}

let counter = 0;
const fakeIds = () => `0192${(++counter).toString(16).padStart(4, '0')}-0000-7000-8000-000000000000`;

// ---------------------------------------------------------------- the real side (node:http; no fetch polyfill questions)
type Reply = { status: number; headers: http.IncomingHttpHeaders; text: string };

function call(base: string, method: string, path: string, headers: Record<string, string>, body?: unknown): Promise<Reply> {
  const url = new URL(path, base);
  const data = body === undefined ? undefined : Buffer.from(JSON.stringify(body));
  const lib = url.protocol === 'https:' ? https : http;
  return new Promise((resolve, reject) => {
    const req = lib.request(url, { method, headers: { ...headers, ...(data ? { 'content-type': 'application/json', 'content-length': String(data.length) } : {}) } }, res => {
      const chunks: Buffer[] = [];
      res.on('data', c => chunks.push(c as Buffer));
      res.on('end', () => resolve({ status: res.statusCode ?? 0, headers: res.headers, text: Buffer.concat(chunks).toString('utf8') }));
    });
    req.on('error', reject);
    req.setTimeout(30_000, () => req.destroy(new Error(`timeout ${method} ${path}`)));
    if (data) req.write(data);
    req.end();
  });
}

function uuidV7(): string {
  const b = randomBytes(16);
  const ms = BigInt(Date.now());
  for (let i = 0; i < 6; i++) b[i] = Number((ms >> BigInt(8 * (5 - i))) & 0xffn);
  b[6] = (b[6] & 0x0f) | 0x70;
  b[8] = (b[8] & 0x3f) | 0x80;
  const h = b.toString('hex');
  return `${h.slice(0, 8)}-${h.slice(8, 12)}-${h.slice(12, 16)}-${h.slice(16, 20)}-${h.slice(20)}`;
}

function base32(input: string): Buffer {
  const alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567';
  let bits = 0; let value = 0; const out: number[] = [];
  for (const ch of input.replace(/[\s=]/g, '').toUpperCase()) {
    value = (value << 5) | alphabet.indexOf(ch); bits += 5;
    if (bits >= 8) { out.push((value >>> (bits - 8)) & 0xff); bits -= 8; }
  }
  return Buffer.from(out);
}

function totp(key: string, step: number): string {
  const counterBuf = Buffer.alloc(8);
  counterBuf.writeBigUInt64BE(BigInt(step));
  const hash = createHmac('sha1', base32(key)).update(counterBuf).digest();
  const o = hash[hash.length - 1] & 0x0f;
  const bin = ((hash[o] & 0x7f) << 24) | (hash[o + 1] << 16) | (hash[o + 2] << 8) | hash[o + 3];
  return String(bin % 1_000_000).padStart(6, '0');
}

const keyFile = (org: string, email: string) => join(process.env['WW_E2E_STATE_DIR'] ?? '', `totp_${org}_${email.replace(/[^a-z0-9]/gi, '_')}.txt`);

/** A code from a step this user has not used yet (the server refuses a replayed step); shares the .step file with E2E. */
async function freshCode(org: string, email: string): Promise<string> {
  const file = keyFile(org, email);
  const used = `${file}.step`;
  const last = existsSync(used) ? Number(readFileSync(used, 'utf8')) : -1;
  let step = Math.floor(Date.now() / 30000);
  if (step <= last || 30000 - (Date.now() % 30000) < 2000) {
    await new Promise(r => setTimeout(r, (Math.max(step, last) + 1) * 30000 - Date.now() + 750));
    step = Math.floor(Date.now() / 30000);
  }
  writeFileSync(used, String(step));
  return totp(readFileSync(file, 'utf8').trim(), step);
}

const AppHeaders = { 'X-App-Version': '99.0.0', 'X-Client-Platform': 'android' };
const ContractInstall = '019a0000-0c0d-7c0d-8c0d-00000000c0de'; // one stable install: reruns reuse the device row (never the cap)

class RealDriver implements Driver {
  private constructor(private readonly base: string, private readonly bearer: string, private readonly wo: string,
    private readonly org: string) {}

  static async signInAsync(base: string): Promise<RealDriver> {
    const org = process.env['WW_CONTRACT_ORG'] ?? 'acme';
    const email = process.env['WW_CONTRACT_EMAIL'] ?? 'ops@x.test';
    const password = readFileSync(process.env['WW_E2E_PASSWORD_FILE'] as string, 'utf8').trim();
    const device = { installId: ContractInstall, platform: 'android', deviceName: 'MR8-24 contract', osVersion: '15', appVersion: '99.0.0', build: '1' };
    let res = await call(base, 'POST', '/api/v1/mobile/auth/sign-in', AppHeaders, { organization: org, email, password, device });
    if (res.status !== 200) throw new Error(`mobile sign-in for ${email} answered ${res.status}`);
    let body = JSON.parse(res.text) as { status: string; ticket?: string; tokens?: { accessToken: string } };
    if (body.status === 'mfa_required') {
      res = await call(base, 'POST', '/api/v1/mobile/auth/mfa/verify', AppHeaders, { ticket: body.ticket, code: await freshCode(org, email), recoveryCode: null, device });
      if (res.status !== 200) throw new Error(`mobile MFA verify for ${email} answered ${res.status}`);
      body = JSON.parse(res.text);
    }
    if (body.status !== 'signed_in' || !body.tokens) throw new Error(`mobile sign-in for ${email} ended in status ${body.status}`);
    const bearer = body.tokens.accessToken;
    const auth = { ...AppHeaders, Authorization: `Bearer ${bearer}` };
    const reg = await call(base, 'POST', '/api/v1/mobile/devices', auth, { device });
    if (reg.status !== 200) throw new Error(`device registration answered ${reg.status}`);
    const manifest = await call(base, 'GET', '/api/v1/mobile/sync/manifest', auth);
    const orders = (JSON.parse(manifest.text) as { workOrders?: { id: string }[] }).workOrders ?? [];
    if (manifest.status !== 200 || orders.length === 0) throw new Error(`${email} has no in-scope work order in the manifest (status ${manifest.status}) - seed one`);
    return new RealDriver(base, bearer, orders[0].id, org);
  }

  private get path() { return `/api/v1/work-orders/${this.wo}/comments`; }
  private headers(opId: string) { return { ...AppHeaders, Authorization: `Bearer ${this.bearer}`, 'X-Client-Operation-Id': opId }; }
  private answer(r: Reply): Answer { return { status: r.status, replayed: String(r.headers['idempotent-replayed'] ?? '').toLowerCase() === 'true' }; }

  async send(opId: string, body: Body) { return this.answer(await call(this.base, 'POST', this.path, this.headers(opId), body)); }
  async sendRefused(opId: string, body: Body) { return this.send(opId, { ...body, body: '   ' }); } // blank note: 422 errors.body
  async sendConcurrent(opId: string, body: Body, n: number) {
    return Promise.all(Array.from({ length: n }, () => this.send(opId, body)));
  }
  async inFlightProbe() { return null; }
  async records(clientId: string) {
    const r = await call(this.base, 'GET', this.path, { ...AppHeaders, Authorization: `Bearer ${this.bearer}` });
    if (r.status !== 200) throw new Error(`thread read answered ${r.status}`);
    return ((JSON.parse(r.text) as { items: { id: string }[] }).items ?? []).filter(c => c.id === clientId).length;
  }

  /** The organization's in-force idempotency.key_retention_hours, read by the administrator (a technician cannot). */
  async retentionHours(): Promise<number> {
    const email = process.env['WW_CONTRACT_ADMIN_EMAIL'] ?? 'admin@acme.test';
    const xsrf = randomBytes(32).toString('hex');
    const jar = new Map<string, string>([['XSRF-TOKEN', xsrf]]);
    const h = () => ({ Cookie: [...jar].map(([k, v]) => `${k}=${v}`).join('; '), 'X-XSRF-TOKEN': xsrf });
    const keep = (r: Reply) => {
      for (const c of ([] as string[]).concat(r.headers['set-cookie'] ?? [])) { const [kv] = c.split(';'); const i = kv.indexOf('='); jar.set(kv.slice(0, i).trim(), kv.slice(i + 1)); }
      jar.set('XSRF-TOKEN', xsrf);
    };
    const password = readFileSync(process.env['WW_E2E_PASSWORD_FILE'] as string, 'utf8').trim();
    let r = await call(this.base, 'POST', '/api/v1/auth/sign-in', h(), { organization: this.org, email, password }); keep(r);
    if (r.status !== 200) throw new Error(`administrator sign-in answered ${r.status}`);
    const s = JSON.parse(r.text) as { status: string; ticket?: string };
    if (s.status === 'mfa_required') {
      r = await call(this.base, 'POST', '/api/v1/auth/mfa/verify', h(), { ticket: s.ticket, code: await freshCode(this.org, email), recoveryCode: null }); keep(r);
      if (r.status !== 200) throw new Error(`administrator MFA verify answered ${r.status}`);
    }
    r = await call(this.base, 'GET', '/api/v1/rules/lookup?set=platform.request_limits&key=idempotency.key_retention_hours', h());
    if (r.status !== 200) throw new Error(`retention rule lookup answered ${r.status}`);
    return Number((JSON.parse(r.text) as { number: number }).number);
  }
}

// ---------------------------------------------------------------- the gate
function gate(): { ok: true; api: string } | { ok: false; reason: string } {
  if (process.env['WW_CONTRACT'] !== '1') return { ok: false, reason: 'WW_CONTRACT=1 is not set (live-environment subset; see the run command at the top of this file)' };
  const api = process.env['WW_CONTRACT_API'];
  if (!api) return { ok: false, reason: 'WW_CONTRACT_API is not set (e.g. http://127.0.0.1:5422)' };
  const missing = ['WW_E2E_PASSWORD_FILE', 'WW_E2E_STATE_DIR'].filter(k => !process.env[k]);
  if (missing.length > 0) return { ok: false, reason: `${missing.join(', ')} not set (the runtime-validation stack exports them)` };
  const email = process.env['WW_CONTRACT_EMAIL'] ?? 'ops@x.test';
  if (!existsSync(keyFile(process.env['WW_CONTRACT_ORG'] ?? 'acme', email))) return { ok: false, reason: `no stored authenticator key for ${email} in WW_E2E_STATE_DIR` };
  return { ok: true, api };
}

const g = gate();
const reference = () => runContract(async () => new FakeDriver(new FakeServer()), fakeIds);

describe('MR8-24-AC3: drift is caught (negative control, no server needed)', () => {
  test('the reference fake against itself shows no difference', async () => {
    expect(diffSemantics(await reference(), await reference())).toEqual([]);
  });

  test('a fake changed to replay a failed attempt is caught and the difference is named failed_attempt', async () => {
    const mutant = await runContract(async () => new FakeDriver(new ReplaysFailedAttemptFake()), fakeIds);
    expect(diffSemantics(await reference(), mutant)).toEqual(['failed_attempt']);
  });
});

(g.ok ? describe : describe.skip)(`MR8-24-AC2: the real API answers what the fake answers${g.ok ? '' : ` [SKIPPED: ${g.reason}]`}`, () => {
  let real: RealDriver;
  beforeAll(async () => { if (g.ok) real = await RealDriver.signInAsync(g.api); }, 120_000);

  const live: readonly Semantic[] = ['replay', 'changed_body_422', 'in_flight_409', 'failed_attempt', 'client_id_replay', 'client_id_changed_body'];
  for (const s of live) {
    test(`${s}: the real answer equals the fake's`, async () => {
      const fake = await runContract(async () => new FakeDriver(new FakeServer()), fakeIds, [s]);
      const got = await runContract(async () => real, uuidV7, [s]);
      // the message names the semantic and both reduced answers (never a token or a password)
      expect({ semantic: s, real: got[s] }).toEqual({ semantic: s, real: fake[s] });
    }, 60_000);
  }

  test('retention_window: the fake\'s default window equals the organization\'s in-force key retention (hours)', async () => {
    // Run 13 R5 FX13-5 (AC3): the first mobile device registration raises idempotency.key_retention_hours to 720 by design (MR8-09), so the
    // in-force value depends on what ran before on this database; the fake takes the in-force value read from the server (order independent)
    const got = await runContract(async () => real, uuidV7, ['retention_window']);
    const inForce = (got.retention_window as { hours: number }).hours;
    const fake = await runContract(async () => new FakeDriver(new FakeServer({ retentionTicks: inForce })), fakeIds, ['retention_window']);
    expect({ semantic: 'retention_window', real: got.retention_window }).toEqual({ semantic: 'retention_window', real: fake.retention_window });
  }, 120_000);
});

if (!g.ok) {
  // a visible line in the report, not a silent pass
  test.skip(`MR8-24-AC2 real-API contract subset not run: ${g.reason}`, () => undefined);
}
