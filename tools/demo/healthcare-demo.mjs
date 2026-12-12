#!/usr/bin/env node
// Run 13b Healthcare demo script (R4 Functional Spec section 10, the demo contract). Node built-ins only, API only, synthetic data only (no patient
// information anywhere, HR29). It runs against a FRESH dev database (migrations applied, dev seed) and walks the 16 steps of the contract, printing one
// narrated line per step. Every HTTP request is recorded (method, masked path, status, step); a status >= 400 fails the run unless the step NAMES it
// (named negatives N1..N8), and a named negative must answer exactly its stated status. The final line prints: requests, failed, named negatives hit.
// The ledger is written to docs/demo/healthcare-demo-ledger.json with ids and timestamps masked so it is stable from run to run.
//
// Environment: WW_DEMO_BASE_URL (default http://127.0.0.1:4471), WW_DEMO_PASSWORD_FILE (the dev users' password FILE; the value is read into memory,
// never printed and never stored), WW_DEMO_STATE_DIR (where authenticator keys of the demo's people are kept between runs; default: a "demo-state"
// folder beside the password file, outside the repository), WW_DEMO_LEDGER (default docs/demo/healthcare-demo-ledger.json).
// Flags: --smoke (steps 1 to 13 only), --until N (stop after step N; for script development only).
//
// ADAPTATIONS to the product as built (the spec's wording is out of date in these places):
// A1. Organizations: the dev seed's "acme" (Acme Facilities) plays Alpha and the seeded "birch" (Birch Fleet Services) plays Bravo; Bravo's
//     administrator is the seeded admin@birch.test. "Main Hospital" is the seeded site North Plant (the seed has no hospital names).
// A2. People: Avery Admin (seeded administrator) opens and ends the impairment (the repairer); Omar Haddad is a second Administrator invited
//     through the API by Avery (no second person with sign rights exists in the seed), set up through the invitation routes (password,
//     authenticator) and designated the site's life-safety officer (A16). The auditor is an external account set up the same way.
// A3. Content is 1.0.3 (the spec's earlier rounds named 1.0.1 and 1.0.2).
// A4. N1 is the repairer refused on the REMOTE sign-off (POST /healthcare/impairments/{id}/sign-remote), 403 separation_of_duties, not 422: the slot
//     path asks for the linked restoration test first (F1549), so the remote path is where separation is the first refusal.
// A5. N2 is an API key (the only non-person actor reachable over HTTP) recording a restoration: 403 regulated_action_person_only. A rule cannot be
//     triggered from the API; the rule refusal is covered by the integration suite.
// A6. Step 3 to 4 order: the response "fire watch established" (choice code fire_watch_established) is recorded before the restoration; the
//     narration keeps the spec's step numbers. The fire watch needs the licensee's own reminder interval (setting
//     healthcare.fire_watch_interval_minutes, drafted by Avery, approved by Omar; the pack ships none), and the watch plan starts when the response
//     is recorded, so its one entry is stamped at the time of recording (slot 1), not at 09:00 of the impairment day.
// A6b. The impairment day is YESTERDAY (site date, America/Chicago): an end at 18:01 today would be in the future; the entries carry a late reason.
// A6c. The door round's follow-up order is created by the person from the failed check (POST /work-orders/{id}/steps/{step}/follow-up); the
//      closeout of WO-4412 is verified by a second person (Omar) before the order is closed.
// A7. Plan revisions: a fresh database numbers the first revision 1, so revision 1 (approved) stands for the spec's rev 3 and revision 2 (approved
//     with a future effective date) stands for rev 4; revision 1 stays current until the effective date.
// A8. The plan checklist record type is hcf_plan_check (Gate 3 fork F1501), not hcf_plan_checklist.
// A9. The packet is POST /exports {kind record_packet, entityType site_file}, answering 202 (or 200 when built in the foreground); its range ends
//     TODAY (the spec's 2026-11-27 predates the records the script creates).
// A10. The work order is created by the script; its title carries "WO-4412" (the product numbers orders itself).
// A11. N6 is the auditor calling a report export route (GET /reports/hcf.door_exceptions/export.csv), 403.
// A12. Step 14 opens a second impairment (the first one is closed by its restoration sign-off) so that the switch-off has an open regulated record
//      to block on; step 15 restores and signs it, then switches off.
// A13. N8: after the switch-off a new impairment at the site answers 404 (the pack's routes are not reachable where the pack is off).
// A14. The plan's review date (mirrored from the register into both revision headers) is three days past, so the packet cover carries one overdue
//      fact (the cover's fourth status); the agency certificate is valid, so no "valid through" item is missing or expired.
// A15. The auditor's role: the pack's role template hcf_auditor is copied into an organization role with the template's own grants (an external
//      account needs a role id at creation, and the template's instance route assigns an existing user).
// A16. Step 15 also completes the review task "Fire protection impairment: restore and verify" of the step-3 impairment: a restoration over the
//      limit leaves that task and its regulated limit clock open after the record closes, and an open regulated clock blocks the switch-off (F1316).
//      The life-safety officer completes it with an outcome (a person's act on the product's own route); the clock is satisfied late. Omar holds
//      that role through the pack's role template hcf_life_safety_officer, instantiated for him at Main Hospital in step 3 (only holders of the
//      review role at the site may complete the task).

import { createHmac, randomBytes, randomUUID } from 'node:crypto';
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { inflateRawSync } from 'node:zlib';

const args = process.argv.slice(2);
const SMOKE = args.includes('--smoke');
const UNTIL = args.includes('--until') ? Number(args[args.indexOf('--until') + 1]) : SMOKE ? 13 : 16;
const BASE = (process.env.WW_DEMO_BASE_URL || 'http://127.0.0.1:4471').replace(/\/$/, '');
const PW_FILE = process.env.WW_DEMO_PASSWORD_FILE;
if (!PW_FILE) { console.error('WW_DEMO_PASSWORD_FILE is required (the dev users\' password file).'); process.exit(2); }
const PASSWORD = readFileSync(PW_FILE, 'utf8').trim(); // in memory only; never printed, never written
const REPO = resolve(dirname(fileURLToPath(import.meta.url)), '..', '..');
const STATE = process.env.WW_DEMO_STATE_DIR || join(dirname(resolve(PW_FILE)), '..', 'demo-state');
const LEDGER = process.env.WW_DEMO_LEDGER || join(REPO, 'docs', 'demo', 'healthcare-demo-ledger.json');
mkdirSync(STATE, { recursive: true });

const PACK = 'healthcare';
const NOTICES = [{ code: 'healthcare_applicability', version: 1 }];
const R4_TYPES = ['hcf_plan_check', 'hcf_agency_inspection', 'hcf_agency_finding'];
const stamp = Date.now().toString(36);

// ------------------------------------------------------------------------------------------------ ledger

const ledger = [];
const notDemonstrable = [];
let step = 0;
let negativesHit = 0;
let failed = 0;
const mask = (p) => p
  .replace(/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/gi, ':id')
  .replace(/\d{4}-\d{2}-\d{2}(T[\d:.]+(Z|[+-]\d{2}:\d{2})?)?/g, ':date')
  .split(stamp).join(':stamp').split(stamp.toUpperCase()).join(':stamp');

class StepFailure extends Error {}

function narrate(n, text) { console.log(`Step ${n}: ${text}`); }

// ------------------------------------------------------------------------------------------------ TOTP (RFC 6238, 30 s, SHA-1)

function base32(input) {
  const a = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567';
  let bits = 0, value = 0; const out = [];
  for (const ch of input.replace(/[\s=]/g, '').toUpperCase()) {
    value = (value << 5) | a.indexOf(ch); bits += 5;
    if (bits >= 8) { out.push((value >>> (bits - 8)) & 0xff); bits -= 8; }
  }
  return Buffer.from(out);
}
function totp(key, s) {
  const c = Buffer.alloc(8); c.writeBigUInt64BE(BigInt(s));
  const h = createHmac('sha1', base32(key)).update(c).digest();
  const o = h[h.length - 1] & 0x0f;
  return String((((h[o] & 0x7f) << 24) | (h[o + 1] << 16) | (h[o + 2] << 8) | h[o + 3]) % 1_000_000).padStart(6, '0');
}
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const keyFile = (org, email) => join(STATE, `totp_${org}_${email.replace(/[^a-z0-9]/gi, '_')}.txt`);
/** A code from a step the server has not yet accepted for this key (no replay): waits for the next 30 s step when needed. */
async function freshCode(file, key) {
  const used = `${file}.step`;
  const last = existsSync(used) ? Number(readFileSync(used, 'utf8')) : -1;
  let s = Math.floor(Date.now() / 30000);
  if (s <= last || 30000 - (Date.now() % 30000) < 2000) { await sleep((Math.max(s, last) + 1) * 30000 - Date.now() + 500); s = Math.floor(Date.now() / 30000); }
  writeFileSync(used, String(s));
  return totp(key, s);
}

// ------------------------------------------------------------------------------------------------ HTTP (one cookie jar per person)

class Person {
  constructor(org, email, name, password = PASSWORD) { Object.assign(this, { org, email, name, jar: new Map(), id: null }); this.secret = () => password; }
  cookie() { return [...this.jar].map(([k, v]) => `${k}=${v}`).join('; '); }
  take(res) {
    for (const c of res.headers.getSetCookie?.() ?? []) {
      const [pair] = c.split(';'); const i = pair.indexOf('=');
      const k = pair.slice(0, i).trim(); const v = pair.slice(i + 1).trim();
      if (/expires=Thu, 01 Jan 1970/i.test(c) || v === '') this.jar.delete(k); else this.jar.set(k, v);
    }
  }
}

/**
 * One recorded request. opts.op sends an operation id; opts.expect names a NAMED negative (its exact status); opts.form sends multipart;
 * opts.raw returns the bytes; opts.apiKey sends an API key and no cookies. A status >= 400 that is not the named one, or a named negative that
 * answers anything else, is a failure (recorded, and the step stops).
 */
async function call(who, method, path, body, opts = {}) {
  const headers = { Accept: 'application/json' };
  if (opts.apiKey) headers['X-Api-Key'] = opts.apiKey;
  else {
    if (!who.jar.has('XSRF-TOKEN') && method !== 'GET') await call(who, 'GET', '/api/v1/auth/xsrf', undefined, { quiet: true });
    if (who.jar.size) headers.Cookie = who.cookie();
    if (who.jar.has('XSRF-TOKEN')) headers['X-XSRF-TOKEN'] = who.jar.get('XSRF-TOKEN');
  }
  if (opts.op) headers['X-Client-Operation-Id'] = opts.op === true ? randomUUID() : opts.op;
  let payload;
  if (opts.form) payload = opts.form;
  else if (body !== undefined) { headers['Content-Type'] = 'application/json'; payload = JSON.stringify(body); }
  let res;
  try { res = await fetch(BASE + path, { method, headers, body: payload, redirect: 'manual' }); }
  catch (e) { throw new StepFailure(`${method} ${mask(path)}: no answer from ${BASE} (${e.cause?.code ?? e.message})`); }
  if (!opts.apiKey) who.take(res);
  const bytes = Buffer.from(await res.arrayBuffer());
  let json = null;
  if (!opts.raw) { const t = bytes.toString('utf8'); try { json = t ? JSON.parse(t) : null; } catch { json = t; } }
  const row = { seq: ledger.length + 1, step, method, path: mask(path.split('?')[0]) + (path.includes('?') ? '?' + mask(path.split('?')[1]) : ''), status: res.status };
  if (opts.expect) { row.namedNegative = opts.negative; row.expected = opts.expect; }
  if (opts.quiet) row.setup = 'xsrf';
  ledger.push(row);
  const code = json && typeof json === 'object' && typeof json.code === 'string' ? json.code : '';
  if (opts.expect) {
    if (res.status === opts.expect && (!opts.code || JSON.stringify(json).includes(opts.code))) { negativesHit += 1; row.outcome = 'named negative hit'; row.code = code || undefined; }
    else { failed += 1; row.outcome = 'named negative MISSED'; throw new StepFailure(`${opts.negative}: ${method} ${mask(path)} answered ${res.status} ${short(json)}, expected ${opts.expect}${opts.code ? ' ' + opts.code : ''}`); }
  } else if (res.status >= 400) {
    failed += 1; row.outcome = 'failed';
    throw new StepFailure(`${method} ${mask(path)} answered ${res.status} ${short(json)}`);
  }
  return { status: res.status, body: opts.raw ? bytes : json, headers: res.headers };
}
const short = (b) => (b == null ? '' : (typeof b === 'string' ? b : JSON.stringify(b)).replace(/"([a-z]*(?:password|credential|key|token|secret|ticket|acceptpath)[a-z]*)":"[^"]*"/gi, '"$1":"***"').slice(0, process.env.WW_DEMO_DEBUG ? 4000 : 400));
const items = (b) => (Array.isArray(b) ? b : b?.items ?? []);
const get = (who, path) => call(who, 'GET', path);
const post = (who, path, body, opts = {}) => call(who, 'POST', path, body, { op: true, ...opts });

// ------------------------------------------------------------------------------------------------ sign-in (password, then the authenticator)

async function signIn(p) {
  const r = await call(p, 'POST', '/api/v1/auth/sign-in', { organization: p.org, email: p.email, password: p.secret() });
  const file = keyFile(p.org, p.email);
  if (r.body.status === 'mfa_enrolment_required') {
    const start = await call(p, 'POST', '/api/v1/auth/mfa/enrol/start', { ticket: r.body.ticket });
    writeFileSync(file, start.body.manualKey);
    const done = await call(p, 'POST', '/api/v1/auth/mfa/enrol/confirm', { ticket: r.body.ticket, enrolmentId: start.body.enrolmentId, code: await freshCode(file, start.body.manualKey), label: 'Demo authenticator' });
    if (!done.body.signedIn) throw new StepFailure(`${p.name}: the authenticator was enrolled but no session was issued`);
  } else if (r.body.status === 'mfa_required') {
    if (!existsSync(file)) throw new StepFailure(`${p.name}: no stored authenticator key in the demo state folder; reset the dev database (dev_stack.ps1 -Action reset)`);
    const v = await call(p, 'POST', '/api/v1/auth/mfa/verify', { ticket: r.body.ticket, code: await freshCode(file, readFileSync(file, 'utf8').trim()), recoveryCode: null });
    if (v.body.status !== 'signed_in') throw new StepFailure(`${p.name}: the code step answered ${v.body.status}`);
  } else if (r.body.status !== 'signed_in') throw new StepFailure(`${p.name}: sign-in answered ${r.body.status}`);
  const me = await get(p, '/api/v1/auth/me');
  p.id = me.body.user?.id ?? me.body.id;
  return p;
}

/** An invited person of acme: Avery invites (role by name), the invitation is accepted with a fresh password (memory only), then the first sign-in enrols. */
async function invite(admin, roleName, fullName, emailTag, siteIds = null) {
  const role = items((await get(admin, '/api/v1/roles')).body).find((r) => r.name === roleName);
  if (!role) throw new StepFailure(`no role named ${roleName}`);
  const email = `demo.${emailTag}.${stamp}@acme.test`;
  const made = await call(admin, 'POST', '/api/v1/users', {
    fullName, email, employeeNumber: null, roleId: role.id, allSites: siteIds === null, siteIds: siteIds ?? [], reason: `Healthcare demo ${roleName}`, primarySiteId: siteIds?.[0] ?? null,
  });
  return accept(made.body.acceptPath, fullName, email);
}
async function accept(acceptPath, fullName, email) {
  const password = `Demo-${randomBytes(12).toString('base64url')}-9a`;
  const p = new Person('acme', email, fullName, password);
  const token = acceptPath.split('#')[1] ?? acceptPath.split('/').pop();
  await call(p, 'POST', '/api/v1/auth/invitations/accept', { token, password, fullName });
  return signIn(p);
}

// ------------------------------------------------------------------------------------------------ small helpers

const ZONE = 'America/Chicago';
function siteDate(offsetDays = 0) {
  const d = new Date(Date.now() + offsetDays * 86400000);
  return new Intl.DateTimeFormat('en-CA', { timeZone: ZONE, year: 'numeric', month: '2-digit', day: '2-digit' }).format(d);
}
function siteInstant(date, hhmm) {
  const probe = new Date(`${date}T12:00:00Z`);
  const off = new Intl.DateTimeFormat('en-US', { timeZone: ZONE, timeZoneName: 'longOffset' }).formatToParts(probe).find((x) => x.type === 'timeZoneName').value.replace('GMT', '') || '+00:00';
  return `${date}T${hhmm}:00${off}`;
}
function pdf(text) { return Buffer.from(`%PDF-1.4\n1 0 obj << /Type /Catalog >> endobj\n% ${text}\ntrailer << /Root 1 0 R >>\n%%EOF\n`, 'ascii'); }
function form(fields, fileName, bytes, type = 'application/pdf') {
  const f = new FormData();
  for (const [k, v] of Object.entries(fields)) if (v != null) f.append(k, String(v));
  if (bytes) f.append('file', new Blob([bytes], { type }), fileName);
  return f;
}
async function listValue(who, listName, code) {
  const lists = items((await get(who, '/api/v1/config/lists')).body);
  const l = lists.find((x) => x.name === listName);
  const v = l?.values?.find((x) => x.code === code);
  if (!v) throw new StepFailure(`no value ${code} in the list ${listName}`);
  return v.id;
}
async function pollUntil(what, fn, ok, ms = 180000) {
  const until = Date.now() + ms; let last;
  while (Date.now() < until) { last = await fn(); if (ok(last)) return last; await sleep(2000); }
  throw new StepFailure(`${what}: not reached within ${ms / 1000} s`);
}
/** The entries of a ZIP (stored or deflated), from its central directory; Node built-ins only. */
function unzip(buf) {
  const out = {}; let eocd = buf.length - 22;
  while (eocd >= 0 && buf.readUInt32LE(eocd) !== 0x06054b50) eocd--;
  if (eocd < 0) return out;
  let p = buf.readUInt32LE(eocd + 16); const n = buf.readUInt16LE(eocd + 10);
  for (let i = 0; i < n; i++) {
    const method = buf.readUInt16LE(p + 10), size = buf.readUInt32LE(p + 20), nameLen = buf.readUInt16LE(p + 28), extra = buf.readUInt16LE(p + 30), comment = buf.readUInt16LE(p + 32);
    const local = buf.readUInt32LE(p + 42); const name = buf.toString('utf8', p + 46, p + 46 + nameLen);
    const start = local + 30 + buf.readUInt16LE(local + 26) + buf.readUInt16LE(local + 28);
    const data = buf.subarray(start, start + size);
    out[name] = method === 8 ? inflateRawSync(data) : data;
    p += 46 + nameLen + extra + comment;
  }
  return out;
}
async function recordVersion(who, id) { return (await get(who, `/api/v1/pack-records/${id}`)).body.recordVersion ?? 1; }
async function patchRecord(who, id, fields) {
  const seen = (await get(who, `/api/v1/pack-records/${id}`)).body;
  return call(who, 'PATCH', `/api/v1/pack-records/${id}`, { fields, rowVersion: seen.rowVersion }, { op: true });
}
async function signSlot(who, id, slotNo = 1, meaning = null) {
  return post(who, `/api/v1/pack-records/${id}/signatures`, {
    slotNo, recordVersion: await recordVersion(who, id), meaning, password: who.secret(), credential: who.secret(), secondFactorCode: null, secondFactor: null,
  });
}
/** Whether the setting has an approved value in force at the site (the settings read lists every key, set or not). */
function fwInForce(view, key) {
  const all = items(view).length ? items(view) : (view?.settings ?? []);
  const it = all.find((x) => (x.key ?? x.code) === key);
  return it != null && (it.value ?? it.current?.value ?? it.inForce?.value) != null;
}
async function woLookups(who) { return (await get(who, '/api/v1/work-orders/lookups')).body; }
async function workOrder(who, title, locationId, assetId, extra = {}) {
  const lk = await woLookups(who);
  const typeId = (lk.types.find((t) => t.code === 'corrective') ?? lk.types[0]).valueId;
  const priorityId = (lk.priorities.find((p) => p.code === 'routine') ?? lk.priorities[0]).valueId;
  const made = await post(who, '/api/v1/work-orders', {
    id: null, title, description: 'Synthetic demo order (Run 13b)', typeId, priorityId, locationId, assetIds: assetId ? [assetId] : [], dueDate: null, estimatedHours: null,
    estimatedCost: null, contactUserId: null, plannedWork: null, occurredAt: null, lateReason: null, ...extra,
  });
  return made.body.id;
}
async function move(who, wo, transition) {
  const rv = (await get(who, `/api/v1/work-orders/${wo}`)).body.rowVersion;
  return post(who, `/api/v1/work-orders/${wo}/transitions`, { transition, rowVersion: rv, reasonId: null, reasonText: null, occurredAt: null, lateReason: null, scheduledStart: null, gateReason: null });
}
async function startOrder(who, wo) {
  const status = (await get(who, `/api/v1/work-orders/${wo}`)).body.status;
  if (['draft', 'pending_approval', 'requested'].includes(status)) await move(who, wo, 'approve');
  await post(who, `/api/v1/work-orders/${wo}/safety-ack`, { occurredAt: null });
  await move(who, wo, 'start');
}
async function closeout(who, wo) {
  const view = (await get(who, `/api/v1/work-orders/${wo}/closeout`)).body ?? {};
  const level = view.level;
  // failure data when the closeout view asks for it: the first active code of each required kind on every asset line, time unknown
  const assetFailures = [];
  if (view.failureRequired) {
    const codes = items((await get(who, '/api/v1/work-orders/failure-codes')).body).filter((c) => c.active ?? true);
    const pick = (kind) => codes.find((c) => c.kind === kind && c.code !== 'other')?.id ?? null;
    const prop = { observed_failure: 'observedFailure', cause: 'cause', mechanism: 'mechanism', failed_component: 'failedComponent', how_detected: 'howDetected', remedy: 'remedy' };
    const required = ['observed_failure', 'cause', 'failed_component', 'how_detected', 'remedy'];
    const order = (await get(who, `/api/v1/work-orders/${wo}`)).body;
    for (const line of (order.assets ?? []).filter((a) => !a.removed)) {
      const f = { lineId: line.lineId, failureOccurredAt: null, failureTimeUnknown: true };
      for (const [k, p] of Object.entries(prop)) { f[`${p}Id`] = required.includes(k) ? pick(k) : null; f[`${p}OtherText`] = null; }
      assetFailures.push(f);
    }
  }
  return post(who, `/api/v1/work-orders/${wo}/closeout`, {
    finding: 'found', whatWasDone: 'Exit sign lamp replaced; the sign lit on test (synthetic)', completionNote: null,
    assetFailures, selfCertReason: null, signature: view.signatureRequired === false ? null : { meaning: 'Completed', credential: null, pin: null, secondFactor: null }, occurredAt: null, lateReason: null,
  });
}
const asset = (who, body) => post(who, '/api/v1/assets', {
  id: null, parentAssetId: null, description: null, manufacturer: null, model: null, serialNumber: null, criticalityLevelId: null, safetyCritical: false, installDate: null,
  purchaseDate: null, purchaseCost: null, replacementValue: null, supplierName: null, catchAll: false, quickCreate: true,
  acknowledgedWarnings: ['similar_name', 'duplicate_serial', 'naming_convention', 'parent_other_location'], clientTime: null, deviceId: null, ...body,
});
const record = (who, recordTypeCode, siteId, title, fields, extra = {}) => post(who, '/api/v1/pack-records', { recordTypeCode, siteId, assetId: null, locationNodeId: null, title, fields, ...extra });

// ------------------------------------------------------------------------------------------------ the steps

const S = {}; // ids carried between steps
const steps = [];
const def = (n, name, fn) => steps.push({ n, name, fn });

def(1, 'Switch the Healthcare pack on', async () => {
  S.avery = await signIn(new Person('acme', 'admin@acme.test', 'Avery Admin'));
  const sites = items((await get(S.avery, '/api/v1/sites')).body);
  S.site = sites.find((s) => s.name === 'North Plant');
  if (!S.site) throw new StepFailure('the seeded site North Plant is missing');
  const pack = items((await get(S.avery, '/api/v1/packs/switches')).body).find((p) => p.code === PACK);
  if (!pack) throw new StepFailure('the healthcare pack is not loaded');
  S.packId = pack.packId;
  const state = pack.sites?.find((x) => x.siteId === S.site.id)?.state;
  if (state !== 'on') await post(S.avery, `/api/v1/packs/${S.packId}/switch`, { scope: 'site', siteId: S.site.id, state: 'on', reason: `Hospital wing live (demo ${stamp})`, noticeConfirmations: NOTICES });
  narrate(1, `Avery Admin switches the Healthcare pack on for Main Hospital (North Plant), confirming the applicability notice ... ${state === 'on' ? 'already on' : 'on'}`);
});

def(2, 'Life-safety class, asset, flag and a licensee PM', async () => {
  const lk = (await get(S.avery, '/api/v1/assets/lookups')).body;
  const sprinkler = lk.classes.find((c) => c.label === 'Sprinkler system' && c.active);
  if (!sprinkler) throw new StepFailure('the switch-on did not provision the Sprinkler system class');
  S.loc = (lk.locations.find((l) => l.siteId === S.site.id && l.open) ?? lk.locations[0]).id;
  S.lookups = lk;
  const made = await asset(S.avery, { name: `Sprinkler riser east wing ${stamp}`, classId: sprinkler.id, locationId: S.loc, tag: `SPR-E-${stamp}` });
  S.riser = made.body.id;
  await post(S.avery, `/api/v1/assets/${S.riser}/flags`, { code: 'healthcare.life_safety', note: 'Set by the life-safety officer' });
  // the licensee's own PM: regulated, the source text typed by the licensee, an effective date; a draft (activation needs a second person)
  const tpl = await post(S.avery, '/api/v1/checklists/templates', { name: `Sprinkler riser check ${stamp}`, kind: 'checklist', description: 'Demo template', producesInspectionRecord: false, attachments: [] }, { op: false });
  const t = (await get(S.avery, `/api/v1/checklists/templates/${tpl.body.id}`)).body;
  const vId = t.versions.find((v) => v.state === 'draft').id;
  const v = (await get(S.avery, `/api/v1/checklists/templates/${tpl.body.id}/versions/${vId}`)).body;
  const put = await call(S.avery, 'PUT', `/api/v1/checklists/templates/${tpl.body.id}/versions/${vId}`, { changeNote: 'Demo', safetyItems: [], rowVersion: v.rowVersion,
    steps: [{ stepType: 'check', label: 'Riser valve open and supervised', required: true, beforeStart: false, blockMode: null, repeatPerAsset: false, onFail: 'none', notifyRoleIds: [], notifyUserIds: [], sequence: 1 }] });
  await post(S.avery, `/api/v1/checklists/templates/${tpl.body.id}/versions/${vId}/publish`, { rowVersion: put.body.rowVersion }, { op: false });
  const lkw = await woLookups(S.avery);
  const pm = await post(S.avery, '/api/v1/scheduling/pm', { id: uuidV7(), schedule: {
    name: `Sprinkler riser quarterly ${stamp}`, description: 'Licensee PM (synthetic demo)', kind: 'maintenance',
    workOrderTypeId: (lkw.types.find((x) => /Routine PM/.test(x.label)) ?? lkw.types[0]).valueId, priorityId: (lkw.priorities.find((p) => p.code === 'routine') ?? lkw.priorities[0]).valueId,
    checklistTemplateId: tpl.body.id, workOrderTemplateId: null, procedureRevision: 'Rev A', estimatedHours: 1, assigneeTeamId: null, leadTimeDays: 14, autoApprove: null,
    openOrderPolicy: 'create_new', seasonMonths: null, activeFrom: null, activeTo: null, regulated: true, hardMaxValue: 4, hardMaxUnit: 'months', earliestAllowedValue: null,
    earliestAllowedUnit: null, sourceCitation: 'Facility policy FP-07, typed by the licensee (synthetic)', intervalEffectiveDate: siteDate(), hardMaxAction: null, earlyCompletionRule: null,
    targets: [{ targetType: 'asset', assetId: S.riser, assetClassId: null, locationId: null, siteId: S.site.id }],
    triggers: [{ id: null, kind: 'calendar', calendar: { intervalN: 3, intervalUnit: 'months', mode: 'fixed', anchorDate: siteDate() }, params: null, active: true }],
    regulatory: true, authority: 'Licensee policy (synthetic)', requirementText: 'Quarterly riser check per the licensee\'s own policy (synthetic)',
  } });
  S.pm = pm.body.id;
  narrate(2, `Avery adds the sprinkler riser to the Sprinkler system class, sets the life-safety flag as a person, and drafts a licensee PM with its typed source and effective date ${siteDate()} ... ${pm.status}`);
});

def(3, 'Impairment opened 08:00, ended 18:01 (over the limit); N1', async () => {
  const day = siteDate(-1);
  S.omar = await invite(S.avery, 'Administrator', 'Omar Haddad', 'omar');
  // Omar is designated the site's life-safety officer through the pack's role template (the review tasks of impairments go to that role)
  await post(S.avery, '/api/v1/role-templates/hcf_life_safety_officer/instances', { userId: S.omar.id, siteId: S.site.id, reason: 'Designated life-safety officer, Main Hospital (synthetic)' });
  const opened = await post(S.avery, '/api/v1/healthcare/impairments', {
    siteId: S.site.id, locationNodeId: S.loc, assetId: S.riser, systemAssetId: S.riser, systemLabel: null, startAt: siteInstant(day, '08:00'),
    reason: 'Sprinkler riser valve replaced, east wing (synthetic demo)', lateReason: 'Entered after the shift (demo)', clientCapturedAt: null, clientRecordKey: `demo-${stamp}`,
  });
  S.imp = opened.body.id;
  // the licensee's own fire watch interval (a setting drafted by Avery, approved by Omar); the pack ships none (HR1)
  const fwKey = 'healthcare.fire_watch_interval_minutes';
  const cur = (await get(S.avery, `/api/v1/healthcare/settings?siteId=${S.site.id}`)).body;
  if (!fwInForce(cur, fwKey)) {
    const draft = await call(S.avery, 'PUT', `/api/v1/healthcare/settings/${fwKey}`, { siteId: S.site.id, value: 60, reason: 'Licensee written fire watch procedure FW-2 (synthetic)', effectiveFrom: siteDate() }, { op: true });
    await post(S.omar, `/api/v1/healthcare/settings/${draft.body.id}/approve`, {});
    S.fwSet = true;
  }
  // A6: the response and the fire watch are recorded in time order, before the restoration (narrated as step 4)
  S.resp = await post(S.avery, `/api/v1/healthcare/impairments/${S.imp}/responses`, {
    choice: 'fire_watch_established', decidedBy: S.avery.id, carriedOutBy: S.avery.id, occurredAt: siteInstant(day, '08:20'), lateReason: 'Entered after the shift (demo)', clientCapturedAt: null,
  });
  S.fwEntry = await post(S.avery, `/api/v1/healthcare/impairments/${S.imp}/fire-watch/entries`, { slotNo: 1, occurredAt: new Date().toISOString(), note: 'No smoke, doors latched (synthetic)', area: 'East wing level 3 corridor', clientCapturedAt: null });
  const restored = await post(S.avery, `/api/v1/healthcare/impairments/${S.imp}/restoration`, { occurredAt: siteInstant(day, '18:01'), restoredAt: siteInstant(day, '18:01'), testNote: 'Flow test by the licensee (synthetic)', lateReason: 'Entered after the shift (demo)', clientCapturedAt: null });
  const over = restored.body.overLimit ?? restored.body.derived?.overLimit;
  const view = (await get(S.avery, `/api/v1/healthcare/impairments/${S.imp}`)).body;
  await post(S.avery, `/api/v1/healthcare/impairments/${S.imp}/sign-remote`, {
    method: 'phone', reason: 'Only person on shift tonight', at: siteInstant(day, '18:05'), recordVersion: view.recordVersion ?? 0, password: S.avery.secret(), credential: S.avery.secret(), secondFactorCode: null,
  }, { expect: 403, negative: 'N1', code: 'separation_of_duties' });
  narrate(3, `Avery opens an impairment for Main Hospital east wing at 08:00 on ${day} and records its end at 18:01: over the limit ${over === true ? 'yes' : String(over)} ... ${restored.status}; N1 the repairer signs the restoration remotely ... 403 separation_of_duties`);
});

def(4, 'Response "fire watch established" and one fire watch entry', async () => {
  await get(S.avery, `/api/v1/healthcare/impairments/${S.imp}`);
  narrate(4, `Avery recorded the response "fire watch established" (decided and carried out by a person) ... ${S.resp.status}, and one fire watch entry ... ${S.fwEntry.status} (recorded in time order before the end, A6)`);
});

def(5, 'Restoration sign-off by a different person with the linked test; N2', async () => {
  const lk = (await get(S.avery, '/api/v1/assets/lookups')).body;
  const power = lk.classes.find((c) => /emergency power/i.test(c.label) && c.active);
  if (!power) throw new StepFailure('no Emergency power source class provisioned');
  const gen = (await asset(S.avery, { name: `Fire pump controller ${stamp}`, classId: power.id, locationId: S.loc, tag: `FPC-${stamp}` })).body.id;
  const reportDoc = await document(S.avery, gen, 'Flow switch test report (synthetic)');
  const test = (await record(S.avery, 'hcf_outside_party_test', S.site.id, 'Flow switch test after restoration', {
    asset: S.riser, company: 'Northline Fire Protection (synthetic)', person: 'R. Dube', performed_at: siteInstant(siteDate(-1), '18:10'), result: 'pass', report: reportDoc, note: null, late_reason: 'Entered after the shift (demo)',
  }, { assetId: S.riser })).body.id; // Gate 4 (CSE-14): the restoration test concerns the impaired system asset
  await signSlot(S.omar, test, 1);
  await post(S.avery, `/api/v1/pack-records/${S.imp}/links`, { linkKind: 'pack_record', targetId: test, targetRevisionNo: null, role: 'restoration_test' });
  const signed = await signSlot(S.omar, S.imp, 1);
  // N2: a service account made for this run holding the healthcare verbs (so the key passes the scope check and reaches the person-only guard),
  // one key minted (the value is held in memory and never printed), used without a session, then revoked
  const sa = await post(S.avery, '/api/v1/service-accounts', { name: `Demo building gateway ${stamp}`, purpose: 'Healthcare demo: shows that a key cannot end an impairment', ownerUserId: S.avery.id,
    scopes: ['healthcare.view', 'healthcare.create'], rowVersion: null }, { op: false });
  const gateway = { id: sa.body.id };
  const minted = await post(S.avery, `/api/v1/service-accounts/${gateway.id}/keys`, { label: `demo ${stamp}`, scopes: null, expiresOn: siteDate(7) });
  await call(null, 'POST', `/api/v1/healthcare/impairments/${S.imp}/restoration`, { occurredAt: new Date().toISOString(), restoredAt: new Date().toISOString() },
    { apiKey: minted.body.key, op: true, expect: 403, negative: 'N2', code: 'regulated_action_person_only' });
  await post(S.avery, `/api/v1/service-accounts/${gateway.id}/keys/${minted.body.id}/revoke`, { reason: 'Demo key, no longer needed' });
  narrate(5, `Omar Haddad, a different person, signs the restoration after the linked flow test ... ${signed.status}; N2 an API key tries to end the impairment ... 403 regulated_action_person_only`);
});

async function document(who, assetId, title) {
  const cat = await listValue(who, 'Document category', 'manual');
  const r = await call(who, 'POST', `/api/v1/assets/${assetId}/documents`, undefined, { form: form({ title, categoryValueId: cat, revisionNote: null }, 'document.pdf', pdf(`${title} ${randomUUID()}`)) });
  return r.body.id;
}

def(6, 'Door round: 20 doors imported, corridor flag in bulk, one failed door', async () => {
  const lk = (await get(S.avery, '/api/v1/assets/lookups')).body;
  const door = lk.classes.find((c) => c.label === 'Door' && c.active);
  if (!door) throw new StepFailure('the switch-on did not provision the Door class');
  const tmpl = await call(S.avery, 'GET', '/api/v1/imports/templates/assets/csv', undefined, { raw: true });
  const header = tmpl.body.toString('utf8').replace(/^﻿/, '').split(/\r?\n/)[0];
  const cols = header.split(',').map((c) => c.trim());
  // the seeded location path code of North Plant / Building A / Floor 1 / Pump room (the import names places by code path)
  const value = (c, i) => ({ external_key: `DEMO-D-${i}-${stamp}`, tag: `D-${i}-${stamp}`, name: `Door D-${i} east wing`, class: 'Door', location: 'NP/BLDA/F1/PR', catch_all: 'no', safety_critical: 'no' })[c] ?? '';
  const rows = Array.from({ length: 20 }, (_, i) => cols.map((c) => value(c, 101 + i)).join(','));
  const up = await post(S.avery, '/api/v1/imports', { kind: 'assets', fileName: 'doors.csv', contentBase64: Buffer.from([header, ...rows].join('\n') + '\n').toString('base64') }, { op: false });
  for (const s of ['dry-run', 'commit']) {
    const det = (await get(S.avery, `/api/v1/imports/${up.body.id}`)).body;
    await post(S.avery, `/api/v1/imports/${up.body.id}/${s}`, { mode: 'create_only', skipBadRows: false, rowVersion: det.rowVersion }, { op: false });
  }
  const doors = [];
  for (let i = 101; i <= 120; i++) {
    const hit = items((await get(S.avery, `/api/v1/work-orders/asset-search?q=D-${i}-${stamp}`)).body).find((a) => a.tag === `D-${i}-${stamp}`);
    if (hit) doors.push(hit.id);
  }
  if (doors.length !== 20) throw new StepFailure(`the import made ${doors.length} of 20 doors`);
  S.doors = doors;
  const bulk = await post(S.avery, '/api/v1/assets/pack-flags/bulk', { flagCode: 'hcf_door_corridor', set: true, assetIds: doors, reason: 'Corridor door survey, east wing (synthetic)' });
  // the round: an order on door D-101 with the pack template hcf.door_round; the roller latch check fails and its follow-up order is created
  const templates = items((await get(S.avery, '/api/v1/checklists/templates?pageSize=200')).body);
  const round = templates.find((t) => t.packItemCode === 'hcf.door_round' || /door round/i.test(t.name));
  if (!round) throw new StepFailure('the switch-on did not provision the door round template');
  const doorLoc = (await get(S.avery, `/api/v1/assets/${doors[0]}`)).body.locationId;
  const wo = await workOrder(S.avery, `Door round east wing ${stamp}`, doorLoc, doors[0], { checklistTemplateIds: [round.id] });
  await startOrder(S.avery, wo);
  const stepsView = (await get(S.avery, `/api/v1/work-orders/${wo}/steps`)).body;
  const all = stepsView.groups.flatMap((g) => g.steps);
  const latch = all.find((s) => /roller latch/i.test(s.label));
  if (!latch) throw new StepFailure('the door round has no roller latch step');
  const failedStep = await call(S.avery, 'PUT', `/api/v1/work-orders/${wo}/steps/${latch.id}`, { result: 'failed', value: null, choiceValue: null, photoIds: [], note: 'Roller latch found on D-101 (synthetic)', skipReason: null, occurredAt: null, lateReason: null, rowVersion: latch.rowVersion }, { op: true });
  S.roundWo = wo;
  // the follow-up order of the failed check: the person creates it from the failed step (the step's on_fail follow_up offers it)
  const fu = await post(S.avery, `/api/v1/work-orders/${wo}/steps/${latch.id}/follow-up`, { otherStepIds: [], createNew: false });
  S.followUp = fu.body.number ?? fu.body.view?.number ?? 'one';
  narrate(6, `Avery imports 20 doors (no flags), sets the corridor flag in bulk as a person (set ${bulk.body.counts?.set}), and a door round fails D-101's latch check (${failedStep.status}), and Avery creates follow-up work order ${S.followUp} from the failed check ... ${fu.status}`);
});

function uuidV7() {
  const b = randomBytes(16); const ms = BigInt(Date.now());
  for (let i = 0; i < 6; i++) b[i] = Number((ms >> BigInt(8 * (5 - i))) & 0xffn);
  b[6] = (b[6] & 0x0f) | 0x70; b[8] = (b[8] & 0x3f) | 0x80;
  const h = b.toString('hex');
  return `${h.slice(0, 8)}-${h.slice(8, 12)}-${h.slice(12, 16)}-${h.slice(16, 20)}-${h.slice(20)}`;
}

def(7, 'Fire control plan: rev 3 approved, rev 4 with a future effective date', async () => {
  const ident = `FCP-MAIN-${stamp.toUpperCase()}`;
  const made = await call(S.avery, 'POST', '/api/v1/procedures', undefined, { op: true, form: form({ title: `${ident} fire control plan`, identifier: ident, kind: 'hcf_fire_control_plan', form: 'attached', siteId: S.site.id }, 'fire-control-plan.pdf', pdf(`${ident} plan (synthetic)`)) });
  S.plan = made.body.id;
  const header1 = made.body.headerRecordId ?? (await get(S.avery, `/api/v1/procedures/${S.plan}`)).body.revisions.find((r) => r.revisionNo === 1).headerRecordId;
  S.reviewDue = siteDate(-3); // A14: the register's next review date has passed, so the packet cover shows one overdue fact
  const hdr = (eff, reason) => ({ author: S.avery.id, approver: S.omar.id, effective_date: eff, reason_for_change: reason, sites_covered: 'Main Hospital', review_date: S.reviewDue });
  await patchRecord(S.avery, header1, hdr(siteDate(), null));
  const approve = (n) => post(S.omar, `/api/v1/documents/${S.plan}/revisions/${n}/approve`, { meaning: 'approved', password: S.omar.secret(), credential: S.omar.secret(), noRetraining: null });
  await approve(1);
  const rev = await post(S.avery, `/api/v1/procedures/${S.plan}/revisions`, { revisionNote: 'Added north annex evacuation route (synthetic)', minorEdit: false });
  const n2 = rev.body.revisionNo ?? 2;
  const header2 = rev.body.headerRecordId ?? (await get(S.avery, `/api/v1/procedures/${S.plan}`)).body.revisions.find((r) => r.revisionNo === n2).headerRecordId;
  S.future = siteDate(30);
  await patchRecord(S.avery, header2, hdr(S.future, 'Added north annex evacuation route'));
  await approve(n2);
  const today = (await get(S.avery, `/api/v1/procedures/${S.plan}?on=${siteDate()}`)).body.currentRevisionNo;
  const later = (await get(S.avery, `/api/v1/procedures/${S.plan}?on=${S.future}`)).body.currentRevisionNo;
  S.planRev = today;
  narrate(7, `Avery registers the fire control plan; Omar approves revision 1 (rev 3 of the spec) and revision ${n2} (rev 4) with effective date ${S.future}: current today ${today}, current on ${S.future} ${later}`);
});

def(8, 'Plan checklist signed (five answers)', async () => {
  const chk = await record(S.avery, 'hcf_plan_check', S.site.id, 'Fire control plan checklist', {
    plan_document_id: S.plan, plan_revision_no: String(S.planRev ?? 1), addressed_in_section_reporting: 'Section 3.2', addressed_in_section_extinguishing: 'Section 4.1',
    addressed_in_section_protection: 'Section 4.4', addressed_in_section_evacuation: 'Section 5.1', addressed_in_section_cooperation: 'Section 6.3', reviewer: S.avery.id, reviewed_on: siteDate(),
  });
  S.check = chk.body.id;
  const signed = await signSlot(S.avery, S.check, 1);
  narrate(8, `Avery records the plan checklist (five topics, "Checklist of topics only") and signs it ... ${signed.status}`);
});

def(9, 'Agency inspection filed with its certificate; a finding linked to WO-4412; N3', async () => {
  const holder = S.riser;
  const cert = await document(S.avery, holder, 'Agency certificate scan (synthetic)');
  const agency = await record(S.avery, 'hcf_agency_inspection', S.site.id, 'Agency inspection AGY-2026-0113', {
    authority: 'State Fire Marshal\'s Office, Region 4 (synthetic)', requirement_label: 'Evidence of agency inspection and approval', inspection_date: siteDate(-20), inspector: 'Inspector R. Vale (synthetic)',
    certificate_number: 'AGY-2026-0113', valid_through: siteDate(340), certificate_file: cert, licensee_frequency_source: 'Facility policy FP-12 (typed by the licensee)',
  });
  S.agency = agency.body.id;
  await post(S.avery, `/api/v1/pack-records/${S.agency}/status`, { toStatus: 'filed', reason: 'Agency letter received' });
  const exit = S.lookups.classes.find((c) => c.active && !/door|sprinkler/i.test(c.label)) ?? S.lookups.classes[0];
  const sign = (await asset(S.avery, { name: `Exit sign 3E ${stamp}`, classId: exit.id, locationId: S.loc, tag: `EX3E-${stamp}` })).body.id;
  S.wo = await workOrder(S.avery, `WO-4412 exit sign lamp, third floor east ${stamp}`, S.loc, sign);
  await startOrder(S.avery, S.wo);
  const finding = await record(S.avery, 'hcf_agency_finding', S.site.id, 'Finding F-1 exit sign', { agency_words: 'Exit sign light out, third floor east', licensee_due_date: siteDate(7), closing_note: null });
  S.finding = finding.body.id;
  await post(S.avery, `/api/v1/pack-records/${S.finding}/links`, { linkKind: 'work_order', targetId: S.wo, targetRevisionNo: null, role: null });
  await post(S.avery, `/api/v1/pack-records/${S.finding}/links`, { linkKind: 'pack_record', targetId: S.agency, targetRevisionNo: null, role: 'agency_record' });
  await patchRecord(S.avery, S.finding, { closing_note: 'Lamp replaced and the sign tested lit (synthetic)' });
  await post(S.avery, `/api/v1/pack-records/${S.finding}/status`, { toStatus: 'closed', reason: 'Finding resolved' }, { expect: 422, negative: 'N3', code: 'close_precondition_failed' });
  narrate(9, 'Avery files the agency inspection with its certificate and records finding F-1 linked to WO-4412; N3 closing the finding before the order has a closeout ... 422 close_precondition_failed');
});

def(10, 'WO-4412 closed with its closeout; the finding closes', async () => {
  await closeout(S.avery, S.wo);
  // the closeout is verified by a second person (Omar), then the order is closed
  const view = (await get(S.avery, `/api/v1/work-orders/${S.wo}/closeout`)).body;
  const cur = view.current ?? view;
  if (/awaiting_verification/.test(JSON.stringify(cur.status ?? cur.state ?? view))) {
    const rv = (await get(S.omar, `/api/v1/work-orders/${S.wo}`)).body.rowVersion;
    await post(S.omar, `/api/v1/work-orders/${S.wo}/verify`, { signature: { meaning: 'Verified', credential: S.omar.secret(), pin: null, secondFactor: null }, rowVersion: rv });
  }
  if ((await get(S.avery, `/api/v1/work-orders/${S.wo}`)).body.status !== 'closed') {
    const rv = (await get(S.avery, `/api/v1/work-orders/${S.wo}`)).body.rowVersion;
    await post(S.avery, `/api/v1/work-orders/${S.wo}/close`, { rowVersion: rv });
  }
  const closed = await post(S.avery, `/api/v1/pack-records/${S.finding}/status`, { toStatus: 'closed', reason: 'Finding resolved' });
  narrate(10, `WO-4412 completes through its closeout and is closed; the finding closes ... ${closed.status}`);
});

def(11, 'Surveyor packet for Main Hospital; N4', async () => {
  const from = `${siteDate().slice(0, 4)}-01-01`, to = siteDate();
  const body = (site) => ({ kind: 'record_packet', entityType: 'site_file', packetKind: 'site_file', entityId: site, from, to, formats: ['readable', 'electronic'], deliveredTo: null, cover: true });
  const req = await post(S.avery, '/api/v1/exports', body(S.site.id));
  const id = req.body.id;
  let progress = '';
  const job = await pollUntil('the site packet is ready', async () => {
    const j = (await get(S.avery, `/api/v1/exports/${id}`)).body;
    if (j.sectionsTotal != null) progress = `${j.sectionsDone} of ${j.sectionsTotal} sections`;
    return j;
  }, (j) => /ready|succeeded|failed/i.test(`${j.state ?? ''} ${j.status ?? ''} ${j.jobStatus ?? ''}`));
  if (/failed/i.test(`${job.state ?? ''} ${job.status ?? ''}`)) throw new StepFailure(`the packet build failed: ${short(job)}`);
  const file = await call(S.avery, 'GET', `/api/v1/exports/${id}/file`, undefined, { raw: true });
  const zip = unzip(file.body);
  const coverName = Object.keys(zip).find((k) => k.endsWith('cover.json'));
  const cover = coverName ? JSON.parse(zip[coverName].toString('utf8')) : null;
  const counts = cover?.counts ? Object.entries(cover.counts).map(([k, v]) => `${k} ${v}`).join(', ') : 'no cover counts';
  S.packetEntries = Object.keys(zip).length;
  S.bravo = await signIn(new Person('birch', 'admin@birch.test', 'Blake Admin'));
  await post(S.bravo, '/api/v1/exports', body(S.site.id), { expect: 404, negative: 'N4' });
  narrate(11, `Avery builds the surveyor packet for Main Hospital, ${from} to ${to} ... ${req.status}, ${progress || 'progress read'}, ${S.packetEntries} files, cover: ${counts}; N4 Bravo's administrator asks for Main Hospital's packet ... 404`);
});

def(12, 'Auditor account, auditor reads; N5 and N6', async () => {
  // A15: the external account needs a role id first, so the pack's role template hcf_auditor (view verbs only) is copied into an organization role
  // with exactly the template's grants (read from the role template list; the template instantiation route assigns a user, which needs the account)
  const tpl = items((await get(S.avery, `/api/v1/role-templates?siteId=${S.site.id}`)).body).find((t) => t.code === 'hcf_auditor');
  if (!tpl) throw new StepFailure('the pack did not provide the role template hcf_auditor');
  const made = await call(S.avery, 'POST', '/api/v1/roles', { name: `${tpl.label} ${stamp}`, description: 'Healthcare demo: copy of the pack role template hcf_auditor', sessionTimeoutOverrideMinutes: null,
    permissions: tpl.grants.map((g) => `${g.area}.${g.verb}`), rowVersion: null });
  const role = { id: made.body.id, name: tpl.label };
  S.auditorRole = role.name;
  const email = `demo.auditor.${stamp}@surveyor.test`;
  const acct = await post(S.avery, '/api/v1/external-accounts', {
    name: 'Lee Park (synthetic surveyor)', email, roleId: role.id, siteIds: [S.site.id], recordTypeCodes: R4_TYPES, dateFrom: siteDate(-30), dateTo: siteDate(1), expiresOn: siteDate(7),
  });
  S.acct = acct.body.id;
  S.auditor = await accept(acct.body.acceptPath, 'Lee Park (synthetic surveyor)', email);
  const seen = items((await get(S.auditor, `/api/v1/pack-records?type=hcf_agency_inspection&siteId=${S.site.id}`)).body).length;
  await get(S.auditor, `/api/v1/pack-records/${S.agency}`);
  await post(S.auditor, '/api/v1/exports', { kind: 'record_packet', entityType: 'site_file', packetKind: 'site_file', entityId: S.site.id, from: siteDate(-30), to: siteDate(), formats: ['readable', 'electronic'], deliveredTo: null, cover: true },
    { expect: 403, negative: 'N5' });
  await call(S.auditor, 'GET', `/api/v1/reports/hcf.door_exceptions/export.csv?siteId=${S.site.id}`, undefined, { expect: 403, negative: 'N6' });
  narrate(12, `Avery creates the auditor account (role ${role.name}, Main Hospital, the three R4 record types, 7 days); the auditor signs in and reads ${seen} agency record(s); N5 the auditor asks for the packet ... 403; N6 the auditor calls an export route ... 403`);
});

def(13, 'Auditor account extended (audited); access log printed', async () => {
  const a = (await get(S.avery, `/api/v1/external-accounts/${S.acct}`)).body;
  const ext = await post(S.avery, `/api/v1/external-accounts/${S.acct}/extend`, { newExpiresOn: siteDate(14), reason: 'Survey visit extended by two days (synthetic)', rowVersion: a.rowVersion });
  const log = items((await get(S.avery, `/api/v1/external-accounts/${S.acct}/access-log`)).body);
  narrate(13, `Avery extends the auditor account to ${siteDate(14)} with a reason ... ${ext.status}; the access log lists ${log.length} read(s)`);
});

def(14, 'Switch-off refused with an open impairment; N7', async () => {
  const opened = await post(S.avery, '/api/v1/healthcare/impairments', {
    siteId: S.site.id, locationNodeId: S.loc, assetId: S.riser, systemAssetId: S.riser, systemLabel: null, startAt: new Date(Date.now() - 3600000).toISOString(),
    reason: 'Riser drain test, east wing (synthetic demo)', lateReason: 'Entered after the drain test began (demo)', clientCapturedAt: null, clientRecordKey: `demo2-${stamp}`,
  });
  S.imp2 = opened.body.id;
  await post(S.avery, `/api/v1/packs/${S.packId}/switch`, { scope: 'site', siteId: S.site.id, state: 'off', reason: 'Wing closed for the season (demo)', noticeConfirmations: null },
    { expect: 409, negative: 'N7', code: 'pack_switch_blocked' });
  narrate(14, 'An impairment is open at Main Hospital; N7 Avery tries to switch the pack off ... 409 (open regulated record)');
});

def(15, 'Impairment closed; switch-off succeeds; records readable; N8', async () => {
  const now = new Date().toISOString();
  await post(S.avery, `/api/v1/healthcare/impairments/${S.imp2}/restoration`, { occurredAt: now, restoredAt: now, testNote: 'Drain test complete (synthetic)', lateReason: null, clientCapturedAt: null });
  const lk = (await get(S.avery, '/api/v1/assets/lookups')).body;
  const power = lk.classes.find((c) => /emergency power/i.test(c.label) && c.active);
  const gen = (await asset(S.avery, { name: `Fire pump controller B ${stamp}`, classId: power.id, locationId: S.loc, tag: `FPCB-${stamp}` })).body.id;
  const test = (await record(S.avery, 'hcf_outside_party_test', S.site.id, 'Flow switch test after the drain test', {
    asset: S.riser, company: 'Northline Fire Protection (synthetic)', person: 'R. Dube', performed_at: now, result: 'pass', report: await document(S.avery, gen, 'Drain test report (synthetic)'), note: null, late_reason: null,
  }, { assetId: S.riser })).body.id; // Gate 4 (CSE-14): the restoration test concerns the impaired system asset
  await signSlot(S.omar, test, 1);
  await post(S.avery, `/api/v1/pack-records/${S.imp2}/links`, { linkKind: 'pack_record', targetId: test, targetRevisionNo: null, role: 'restoration_test' });
  await signSlot(S.omar, S.imp2, 1);
  // A16: the over-limit impairment of step 3 is closed, but its review task "restore and verify" stays open with its regulated limit clock (a
  // restoration over the limit never satisfies the clock); the life-safety officer completes the task with an outcome, which satisfies the clock (late)
  let reviewed = 0;
  for (const t of items((await get(S.avery, '/api/v1/reviews/tasks?state=open')).body).filter((x) => [S.imp, S.imp2].includes(x.subjectId))) {
    await post(S.omar, `/api/v1/reviews/tasks/${t.id}/complete`, { outcome: 'Restored at 18:01, over the limit; fire watch was kept; reviewed by the life-safety officer (synthetic)' });
    reviewed += 1;
  }
  S.reviewed = reviewed;
  const off = await post(S.avery, `/api/v1/packs/${S.packId}/switch`, { scope: 'site', siteId: S.site.id, state: 'off', reason: 'Wing closed for the season (demo)', noticeConfirmations: null });
  const still = await get(S.avery, `/api/v1/pack-records/${S.agency}`);
  await post(S.avery, '/api/v1/healthcare/impairments', {
    siteId: S.site.id, locationNodeId: S.loc, assetId: S.riser, systemAssetId: S.riser, systemLabel: null, startAt: now, reason: 'After switch-off (synthetic demo)', lateReason: null, clientCapturedAt: null, clientRecordKey: `demo3-${stamp}`,
  }, { expect: 404, negative: 'N8' });
  narrate(15, `The second impairment is restored and signed by Omar; Omar, the life-safety officer, completes ${S.reviewed} open review task(s) of the over-limit impairment; the switch-off succeeds ... ${off.status}; the agency record is still readable ... ${still.status}; N8 a new impairment ... 404`);
});

def(16, 'Summary', async () => { /* printed below */ });

// ------------------------------------------------------------------------------------------------ run

let aborted = null;
for (const s of steps) {
  if (s.n > UNTIL) break;
  step = s.n;
  try { await s.fn(); }
  catch (e) {
    if (!(e instanceof StepFailure)) { failed += 1; }
    aborted = { step: s.n, name: s.name, reason: e instanceof StepFailure ? e.message : `script error: ${e.stack ?? e}` };
    console.log(`Step ${s.n}: ${s.name} ... FAILED: ${aborted.reason}`);
    break;
  }
}
const expectedNegatives = { 13: 6, 16: 8 }[UNTIL] ?? null;
const out = {
  contract: 'Run 13b R4 Functional Spec section 10', mode: SMOKE ? 'smoke (steps 1 to 13)' : UNTIL < 16 ? `until step ${UNTIL}` : 'full (steps 1 to 16)', baseUrl: '(masked)', ranAt: ':date',
  requests: ledger.length, failed: failed + negativesHit, unexpected: failed, namedNegativesHit: negativesHit, expectedNamedNegatives: expectedNegatives, aborted, notDemonstrable, entries: ledger,
};
mkdirSync(dirname(LEDGER), { recursive: true });
writeFileSync(LEDGER, JSON.stringify(out, null, 2) + '\n');
const failedTotal = failed + negativesHit; // the contract's "failed" counts every status >= 400, named negatives included
if (UNTIL >= 16 && !aborted) narrate(16, `Summary: requests ${ledger.length}, failed ${failedTotal} (must equal the named negatives hit: ${negativesHit}), unexpected ${failed}`);
console.log(`requests ${ledger.length}, failed ${failedTotal}, named negatives hit ${negativesHit}`);
const ok = !aborted && failed === 0 && (expectedNegatives == null || negativesHit === expectedNegatives);
process.exit(ok ? 0 : 1);
