#!/usr/bin/env node
// Run 8 MR8-27: the mobile performance measurement (not shipped in the product; no dependency beyond Node 20+).
// Against a RUNNING API (default http://127.0.0.1:5422) it signs in as the perf technician through the mobile token route
// (enrolling an authenticator through the public enrolment routes on its first run; the TOTP secret is kept in a file and
// never printed), replays the app's own pull (mobile/src/sync/runtime.ts pullAsync: manifest, then /sync/changes for
// work_order, lookup, asset, count until a short page, then /sync/fetch for ids the manifest names but the pull did not
// bring, then /mobile/config), measures a settle pass, an idle pass, a small change set and the delta pass after it, the
// /sync/catalogue of the perf storerooms (informational: the app's pull does not call it today), and the queue: a 2000-op
// fixture of client-side ops replayed one at a time through the EXISTING write routes (D9: there is no batch endpoint) with
// X-Client-Operation-Id, the first 100 timed. psql (inside the PostgreSQL container, superuser password from a file handed
// to docker as an environment variable, never on a command line) records the data set, the idempotency table before and
// after, and EXPLAIN (ANALYZE, BUFFERS) of every manifest collection query (scripts/perf/run8-explain.sql).
// Output: a markdown report (each number with its method, the machine state, met / missed against the three targets, the
// AC3 index list) and the raw JSON beside it. A missed target is recorded, never hidden (R8-57).
//
// Secrets: the user's password, the TOTP secret, the recovery codes, the database password, access and refresh tokens are
// never printed, logged or written to the report. Usually started by scripts/perf/run8-measure.ps1.
import http from 'node:http';
import zlib from 'node:zlib';
import os from 'node:os';
import fs from 'node:fs';
import path from 'node:path';
import crypto from 'node:crypto';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const repo = path.resolve(here, '..', '..');

// ------------------------------------------------------------------------------------------------ arguments

function parseArgs(argv) {
  const a = {
    api: 'http://127.0.0.1:5422', org: 'perf8', email: 'perf.tech@perf8.test', db: '', container: 'wrenchwell-pg18', pgUser: 'postgres',
    outDir: '', report: '', totpFile: '', appVersion: '99.0.0', pageSize: 500, changeSet: 20, pushTotal: 2000, pushTimed: 100,
    passesPerDay: 32, rttMs: 0, skipPush: false, skipCatalogue: false, skipExplain: false,
  };
  for (let i = 2; i < argv.length; i++) {
    const k = argv[i];
    const v = () => { const x = argv[++i]; if (x === undefined) throw new Error(`${k} needs a value`); return x; };
    switch (k) {
      case '--api': a.api = v(); break;
      case '--org': a.org = v(); break;
      case '--email': a.email = v(); break;
      case '--db': a.db = v(); break;
      case '--container': a.container = v(); break;
      case '--pg-user': a.pgUser = v(); break;
      case '--out-dir': a.outDir = v(); break;
      case '--report': a.report = v(); break;
      case '--totp-file': a.totpFile = v(); break;
      case '--app-version': a.appVersion = v(); break;
      case '--page-size': a.pageSize = Number(v()); break;
      case '--change-set': a.changeSet = Number(v()); break;
      case '--push-total': a.pushTotal = Number(v()); break;
      case '--push-timed': a.pushTimed = Number(v()); break;
      case '--passes-per-day': a.passesPerDay = Number(v()); break;
      case '--rtt-ms': a.rttMs = Number(v()); break;
      case '--skip-push': a.skipPush = true; break;
      case '--skip-catalogue': a.skipCatalogue = true; break;
      case '--skip-explain': a.skipExplain = true; break;
      default: throw new Error(`unknown argument ${k}`);
    }
  }
  if (!/^wrenchwell_[0-9]{8}_[a-z0-9_]+$/.test(a.db)) throw new Error('--db must be a run-scoped database name (wrenchwell_<date>_...)');
  if (!/^perf[a-z0-9]{0,12}$/.test(a.org)) throw new Error('--org must be the dedicated performance organization (perf...)');
  if (!a.outDir) throw new Error('--out-dir is required');
  if (!a.totpFile) throw new Error('--totp-file is required (the authenticator secret file; created on the first run)');
  for (const n of ['pageSize', 'changeSet', 'pushTotal', 'pushTimed', 'passesPerDay', 'rttMs']) {
    if (!Number.isFinite(a[n]) || a[n] < 0) throw new Error(`--${n} must be a number from 0`);
  }
  if (a.pushTimed > a.pushTotal) a.pushTimed = a.pushTotal;
  a.report ||= path.join(a.outDir, 'MR8-27_report.md');
  return a;
}

const args = parseArgs(process.argv);
const userPasswordFile = process.env.WW_PERF_USER_PASSWORD_FILE ?? '';
const superPasswordFile = process.env.WW_PERF_SUPER_PASSWORD_FILE ?? '';
if (!userPasswordFile || !fs.existsSync(userPasswordFile)) throw new Error('WW_PERF_USER_PASSWORD_FILE must name the dev users\' password file');
if (!superPasswordFile || !fs.existsSync(superPasswordFile)) throw new Error('WW_PERF_SUPER_PASSWORD_FILE must name the database superuser password file');
const readSecret = f => fs.readFileSync(f, 'utf8').replace(/^﻿/, '').trim();
fs.mkdirSync(args.outDir, { recursive: true });
const logFile = path.join(args.outDir, 'run8-measure.log');
const log = m => { const line = `${new Date().toISOString()} ${m}`; console.log(line); fs.appendFileSync(logFile, line + '\n'); };
const results = { args: { ...args }, started: new Date().toISOString(), phases: {}, errors: [] };

// ------------------------------------------------------------------------------------------------ helpers

function uuidv7() {
  const b = crypto.randomBytes(16);
  const ts = BigInt(Date.now());
  for (let i = 0; i < 6; i++) b[i] = Number((ts >> BigInt(8 * (5 - i))) & 0xffn);
  b[6] = (b[6] & 0x0f) | 0x70;
  b[8] = (b[8] & 0x3f) | 0x80;
  const h = b.toString('hex');
  return `${h.slice(0, 8)}-${h.slice(8, 12)}-${h.slice(12, 16)}-${h.slice(16, 20)}-${h.slice(20)}`;
}

const base32Decode = s => {
  const alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567';
  let bits = 0, value = 0; const out = [];
  for (const ch of s.replace(/[\s=]/g, '').toUpperCase()) {
    const idx = alphabet.indexOf(ch);
    if (idx < 0) throw new Error('the authenticator key is not base32');
    value = (value << 5) | idx; bits += 5;
    if (bits >= 8) { out.push((value >>> (bits - 8)) & 0xff); bits -= 8; }
  }
  return Buffer.from(out);
};

function totp(secret, step) {
  const counter = Buffer.alloc(8);
  counter.writeBigUInt64BE(BigInt(step));
  const h = crypto.createHmac('sha1', secret).update(counter).digest();
  const o = h[h.length - 1] & 0x0f;
  const bin = ((h[o] & 0x7f) << 24) | (h[o + 1] << 16) | (h[o + 2] << 8) | h[o + 3];
  return String(bin % 1_000_000).padStart(6, '0');
}

const stepNow = () => Math.floor(Date.now() / 1000 / 30);
const sleep = ms => new Promise(r => setTimeout(r, ms));

/** A code for a 30-second step not yet used by this script (the server refuses a step twice). */
async function freshCode(totpState) {
  while (stepNow() <= (totpState.lastStep ?? 0)) await sleep(1000);
  const step = stepNow();
  totpState.lastStep = step;
  fs.writeFileSync(args.totpFile, JSON.stringify(totpState), { encoding: 'utf8', mode: 0o600 });
  return totp(base32Decode(totpState.secret), step);
}

const pathTemplate = p => p.replace(/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/gi, '{id}').replace(/cursor=[^&]+/, 'cursor=..');
const agent = new http.Agent({ keepAlive: true, maxSockets: 1 }); // one connection, one request at a time: a phone's queue
const session = { access: '', refresh: '', deviceId: '' };

/**
 * One HTTP exchange with byte counts: request line + headers + body out; status line + headers + body (as sent on the wire)
 * in. ms = first byte sent to last byte read (server time on the loopback). The bearer token is never logged.
 */
function exchange(method, p, { body, headers = {}, bearer = true } = {}) {
  const url = new URL(p, args.api);
  const payload = body === undefined ? null : Buffer.from(JSON.stringify(body));
  const h = { Accept: 'application/json', 'Accept-Encoding': 'gzip, br', 'X-App-Version': args.appVersion, 'X-Client-Platform': 'android', ...headers };
  if (bearer && session.access) h.Authorization = `Bearer ${session.access}`;
  if (bearer && session.deviceId) h['X-Device-Id'] = session.deviceId;
  if (payload) { h['Content-Type'] = 'application/json'; h['Content-Length'] = String(payload.length); }
  const reqHeaderBytes = `${method} ${url.pathname}${url.search} HTTP/1.1\r\nHost: ${url.host}\r\n`.length
    + Object.entries(h).reduce((n, [k, v]) => n + k.length + String(v).length + 4, 0) + 2;
  return new Promise((resolve, reject) => {
    const t0 = process.hrtime.bigint();
    const req = http.request(url, { method, headers: h, agent }, res => {
      const chunks = []; let wire = 0;
      res.on('data', c => { chunks.push(c); wire += c.length; });
      res.on('end', () => {
        const ms = Number(process.hrtime.bigint() - t0) / 1e6;
        const raw = Buffer.concat(chunks);
        const enc = String(res.headers['content-encoding'] ?? '');
        let decoded = raw;
        try {
          if (enc === 'gzip') decoded = zlib.gunzipSync(raw); else if (enc === 'br') decoded = zlib.brotliDecompressSync(raw);
        } catch { /* keep raw */ }
        let respHeaderBytes = `HTTP/1.1 ${res.statusCode} ${res.statusMessage ?? ''}\r\n`.length + 2;
        for (let i = 0; i < res.rawHeaders.length; i += 2) respHeaderBytes += res.rawHeaders[i].length + res.rawHeaders[i + 1].length + 4;
        let json = null;
        try { json = decoded.length > 0 ? JSON.parse(decoded.toString('utf8')) : null; } catch { json = null; }
        resolve({
          method, path: pathTemplate(url.pathname + url.search), status: res.statusCode, ms,
          reqBytes: reqHeaderBytes + (payload?.length ?? 0), respWireBytes: respHeaderBytes + wire, bodyWireBytes: wire,
          bodyDecodedBytes: decoded.length, encoding: enc || 'identity', json,
          retryAfter: res.headers['retry-after'] ?? null,
        });
      });
      res.on('error', reject);
    });
    req.on('error', reject);
    req.setTimeout(120_000, () => req.destroy(new Error(`timeout ${pathTemplate(p)}`)));
    if (payload) req.write(payload);
    req.end();
  });
}

/** A bearer call that refreshes the 15-minute access token once on a 401 (as the app does), never logging a token. */
async function call(method, p, opts = {}) {
  let r = await exchange(method, p, opts);
  if (r.status === 401 && opts.bearer !== false && session.refresh) {
    const ref = await exchange('POST', '/api/v1/mobile/auth/refresh', { body: { refreshToken: session.refresh, deviceId: session.deviceId }, bearer: false });
    const t = ref.json?.tokens ?? ref.json;
    if (ref.status === 200 && t?.accessToken) {
      session.access = t.accessToken; session.refresh = t.refreshToken ?? session.refresh;
      log('access token refreshed');
      r = await exchange(method, p, opts);
    }
  }
  return r;
}

const strip = r => { const { json, ...rest } = r; return rest; };
const sum = (rows, k) => rows.reduce((n, r) => n + (r[k] ?? 0), 0);
const fmtBytes = n => n >= 1e6 ? `${(n / 1e6).toFixed(2)} MB` : n >= 1e3 ? `${(n / 1e3).toFixed(1)} kB` : `${n} B`;
const round = (n, d = 1) => Number.isFinite(n) ? Number(n.toFixed(d)) : n;

/** Transfer time at a link speed: every byte both ways at bps, plus the measured server time, plus an optional RTT per request. */
function linkTime(rows, bps) {
  const bytes = sum(rows, 'reqBytes') + sum(rows, 'respWireBytes');
  const serverS = sum(rows, 'ms') / 1000;
  const transferS = bytes * 8 / bps;
  const rttS = rows.length * args.rttMs / 1000;
  return { requests: rows.length, bytes, serverS: round(serverS, 2), transferS: round(transferS, 2), rttS: round(rttS, 2), totalS: round(serverS + transferS + rttS, 2) };
}

// ------------------------------------------------------------------------------------------------ psql (inside the container)

function psql(sqlText, vars = {}) {
  const env = { ...process.env, PGPASSWORD: readSecret(superPasswordFile) };
  const argv = ['exec', '-i', '-e', 'PGPASSWORD', args.container, 'psql', '-h', '127.0.0.1', '-U', args.pgUser, '-d', args.db, '-X', '-q', '-A', '-t', '-v', 'ON_ERROR_STOP=1'];
  for (const [k, v] of Object.entries(vars)) argv.push('-v', `${k}=${v}`);
  argv.push('-f', '-');
  const t0 = Date.now();
  const r = spawnSync('docker', argv, { input: sqlText, env, encoding: 'utf8', maxBuffer: 256 * 1024 * 1024, windowsHide: true });
  if (r.error) throw r.error;
  if (r.status !== 0) throw new Error(`psql exit ${r.status}: ${(r.stderr ?? '').split('\n').slice(0, 5).join(' | ')}`);
  return { out: r.stdout, ms: Date.now() - t0 };
}

const sqlVars = { org_code: args.org, tech_email: args.email };

function dbFacts(label) {
  const sql = String.raw`
SELECT id AS org_id FROM platform.organization WHERE code = :'org_code' \gset
SELECT u.id AS tech_id FROM app.app_user u WHERE u.org_id = :'org_id' AND lower(u.email) = lower(:'tech_email') \gset
SELECT json_build_object(
  'idem_rows_all', (SELECT count(*) FROM app.idempotency_key),
  'idem_rows_org', (SELECT count(*) FROM app.idempotency_key WHERE org_id = :'org_id'),
  'idem_rows_tech', (SELECT count(*) FROM app.idempotency_key WHERE org_id = :'org_id' AND principal_id = :'tech_id'),
  'idem_table_bytes', pg_table_size('app.idempotency_key'),
  'idem_total_bytes', pg_total_relation_size('app.idempotency_key'),
  'idem_index_bytes', pg_indexes_size('app.idempotency_key'),
  'idem_avg_row_bytes', (SELECT coalesce(avg(pg_column_size(k.*)), 0)::int FROM app.idempotency_key k WHERE org_id = :'org_id' AND principal_id = :'tech_id'),
  'open_assigned_orders', (SELECT count(DISTINCT w.id) FROM app.work_order w JOIN app.work_order_assignment a ON a.org_id = w.org_id AND a.work_order_id = w.id
      WHERE w.org_id = :'org_id' AND a.state = 'active' AND a.assignee_user_id = :'tech_id' AND w.status IN ('approved','planned','scheduled','in_progress','on_hold')),
  'assets', (SELECT count(*) FROM app.asset WHERE org_id = :'org_id'),
  'parts', (SELECT count(*) FROM app.part WHERE org_id = :'org_id'),
  'parts_stocked_in_pf8_rooms', (SELECT count(DISTINCT b.part_id) FROM app.stock_balance b JOIN app.stock_location bin ON bin.org_id = b.org_id AND bin.id = b.bin_id
      JOIN app.stock_location room ON room.org_id = bin.org_id AND room.id = bin.parent_id WHERE b.org_id = :'org_id' AND room.code LIKE 'PF8-S%'),
  'devices', (SELECT count(*) FROM app.mobile_device WHERE org_id = :'org_id'),
  'comments_on_pf8_orders', (SELECT count(*) FROM app.comment c WHERE c.org_id = :'org_id'),
  'storerooms', (SELECT coalesce(json_agg(json_build_object('id', l.id, 'code', l.code) ORDER BY l.code), '[]'::json) FROM app.stock_location l
      WHERE l.org_id = :'org_id' AND l.kind = 'storeroom' AND l.code LIKE 'PF8-S%'),
  'pf8_rows_outside_perf_org', (SELECT (SELECT count(*) FROM app.asset WHERE tag LIKE 'PF8-A-%' AND org_id <> :'org_id')
      + (SELECT count(*) FROM app.part WHERE part_number LIKE 'PF8-P-%' AND org_id <> :'org_id')
      + (SELECT count(*) FROM app.work_order WHERE title LIKE 'PF8 perf job %' AND org_id <> :'org_id')),
  'pg_version', version(), 'db_bytes', pg_database_size(current_database()), 'at', now())::jsonb;
`;
  const r = psql(sql, sqlVars);
  const facts = JSON.parse(r.out.trim().split('\n').filter(Boolean).pop());
  log(`db facts (${label}): idempotency rows org=${facts.idem_rows_org} table=${fmtBytes(facts.idem_total_bytes)}; orders=${facts.open_assigned_orders} assets=${facts.assets} parts=${facts.parts_stocked_in_pf8_rooms} devices=${facts.devices}`);
  return facts;
}

// ------------------------------------------------------------------------------------------------ machine state

async function cpuBusy(sampleMs = 1000) {
  const a = os.cpus();
  await sleep(sampleMs); // an idle wait: the sample measures the machine, not this script
  const b = os.cpus();
  let idle = 0, total = 0;
  b.forEach((c, i) => {
    const pa = a[i].times, pb = c.times;
    const d = k => pb[k] - pa[k];
    idle += d('idle'); total += d('user') + d('nice') + d('sys') + d('irq') + d('idle');
  });
  return total > 0 ? round(100 * (1 - idle / total), 1) : null;
}

async function machineState(label) {
  const git = (...g) => { const r = spawnSync('git', ['-C', repo, ...g], { encoding: 'utf8', windowsHide: true }); return r.status === 0 ? r.stdout.trim() : 'unknown'; };
  const dockerMem = (() => {
    const r = spawnSync('docker', ['stats', '--no-stream', '--format', '{{.Name}} {{.MemUsage}} {{.CPUPerc}}', args.container], { encoding: 'utf8', windowsHide: true });
    return r.status === 0 ? r.stdout.trim() : 'unavailable';
  })();
  const s = {
    label, at: new Date().toISOString(), platform: `${os.type()} ${os.release()} ${os.arch()}`,
    cpu: `${os.cpus()[0]?.model?.trim()} x${os.cpus().length}`, cpuBusyPct: await cpuBusy(1000), totalMemGB: round(os.totalmem() / 2 ** 30, 2),
    freeMemGB: round(os.freemem() / 2 ** 30, 2), node: process.version, gitHead: git('rev-parse', 'HEAD'), gitBranch: git('rev-parse', '--abbrev-ref', 'HEAD'),
    gitDirty: git('status', '--porcelain').length > 0, dbContainer: dockerMem,
  };
  log(`machine (${label}): free ${s.freeMemGB} of ${s.totalMemGB} GB, cpu busy ${s.cpuBusyPct} %, head ${s.gitHead.slice(0, 12)}`);
  return s;
}

// ------------------------------------------------------------------------------------------------ sign-in (MFA enrolment on the first run)

function loadTotp() {
  if (!fs.existsSync(args.totpFile)) return null;
  const t = JSON.parse(readSecret(args.totpFile));
  return t?.secret ? t : null;
}

async function webXsrf() {
  const url = new URL(`/api/v1/auth/organization?org=${encodeURIComponent(args.org)}`, args.api);
  return new Promise((resolve, reject) => {
    http.get(url, { agent }, res => {
      res.resume();
      const cookies = [].concat(res.headers['set-cookie'] ?? []);
      const c = cookies.map(x => /^XSRF-TOKEN=([^;]+)/.exec(x)).find(Boolean);
      res.on('end', () => (c ? resolve(c[1]) : reject(new Error('no XSRF cookie on the web GET'))));
    }).on('error', reject);
  });
}

async function enrol(ticket) {
  log('the technician has no authenticator yet: enrolling one through the public enrolment routes (secret kept in the TOTP file, never printed)');
  // the XSRF cookie arrives on a GET (Pipeline.cs); the public enrolment POSTs double-submit it (cookie + X-XSRF-TOKEN, no Origin)
  const xsrf = await webXsrf();
  const headers = { Cookie: `XSRF-TOKEN=${xsrf}`, 'X-XSRF-TOKEN': xsrf };
  const start = await exchange('POST', '/api/v1/auth/mfa/enrol/start', { body: { ticket }, headers, bearer: false });
  if (start.status !== 200 || !start.json?.manualKey || !start.json?.enrolmentId) throw new Error(`enrolment start answered ${start.status}`);
  const state = { secret: String(start.json.manualKey).replace(/\s+/g, ''), lastStep: 0, enrolledAt: new Date().toISOString(), org: args.org, email: args.email };
  fs.writeFileSync(args.totpFile, JSON.stringify(state), { encoding: 'utf8', mode: 0o600 });
  const code = await freshCode(state);
  const confirm = await exchange('POST', '/api/v1/auth/mfa/enrol/confirm', {
    body: { ticket, enrolmentId: start.json.enrolmentId, code, label: 'PF8 perf measurer' }, headers, bearer: false,
  });
  if (confirm.status !== 200) throw new Error(`enrolment confirm answered ${confirm.status}`);
  if (Array.isArray(confirm.json?.recoveryCodes)) {
    fs.writeFileSync(`${args.totpFile}.recovery`, JSON.stringify(confirm.json.recoveryCodes), { encoding: 'utf8', mode: 0o600 });
  }
  log('authenticator enrolled');
}

function installId() {
  const f = path.join(args.outDir, 'run8-measure.install.json'); // the same install (device row) on every run
  if (fs.existsSync(f)) return JSON.parse(fs.readFileSync(f, 'utf8')).installId;
  const id = crypto.randomUUID();
  fs.writeFileSync(f, JSON.stringify({ installId: id }));
  return id;
}

async function signIn() {
  const password = readSecret(userPasswordFile);
  const device = { installId: installId(), platform: 'android', deviceName: 'PF8 perf measurer', osVersion: '15', appVersion: args.appVersion, build: '9900' };
  const first = async () => exchange('POST', '/api/v1/mobile/auth/sign-in', { body: { organization: args.org, email: args.email, password, device }, bearer: false });
  let r = await first();
  if (r.json?.status === 'mfa_enrolment_required') {
    await enrol(r.json.ticket);
    r = await first();
  }
  if (r.json?.status === 'mfa_required') {
    const state = loadTotp();
    if (!state) throw new Error('the technician has an authenticator but the TOTP file is missing; reset the factor or supply the file');
    const code = await freshCode(state);
    r = await exchange('POST', '/api/v1/mobile/auth/mfa/verify', { body: { ticket: r.json.ticket, code, device }, bearer: false });
  }
  const t = r.json?.tokens;
  if (r.json?.status !== 'signed_in' || !t?.accessToken) throw new Error(`mobile sign-in did not complete (HTTP ${r.status}, status ${r.json?.status ?? 'none'})`);
  session.access = t.accessToken; session.refresh = t.refreshToken; session.deviceId = t.deviceId;
  log('signed in as the perf technician (mobile bearer)');
}

// ------------------------------------------------------------------------------------------------ the app's pull

const Collections = ['work_order', 'lookup', 'asset', 'count'];
const cursors = {};

async function pullPass(name) {
  const rows = [];
  const t0 = Date.now();
  const perCollection = {};
  const m = await call('GET', '/api/v1/mobile/sync/manifest');
  rows.push(strip(m));
  if (m.status !== 200) results.errors.push(`${name}: manifest answered ${m.status}`);
  const manifest = m.json ?? {};
  const got = {};
  for (const c of Collections) {
    got[c] = new Set();
    const cr = [];
    for (let page = 0; page < 40; page++) {
      const q = `/api/v1/mobile/sync/changes?collection=${c}${cursors[c] ? `&cursor=${encodeURIComponent(cursors[c])}` : ''}`;
      const r = await call('GET', q);
      cr.push({ ...strip(r), items: r.json?.items?.length ?? 0 });
      if (r.status === 422 && cursors[c]) { delete cursors[c]; break; }
      if (r.status !== 200 || !Array.isArray(r.json?.items)) { results.errors.push(`${name}: changes ${c} answered ${r.status}`); break; }
      for (const it of r.json.items) if (it?.id) got[c].add(String(it.id));
      cursors[c] = r.json.cursor;
      if (r.json.items.length < args.pageSize) break;
    }
    rows.push(...cr);
    perCollection[c] = { requests: cr.length, items: sum(cr, 'items'), bytes: sum(cr, 'respWireBytes'), serverMs: round(sum(cr, 'ms')) };
  }
  // fetch what the manifest names but this pass did not bring (the device's held set is "everything received so far")
  const held = results.held ??= { work_order: new Set(), asset: new Set(), count: new Set() };
  for (const c of ['work_order', 'asset', 'count']) for (const id of got[c] ?? []) held[c].add(id);
  const named = {
    work_order: (manifest.workOrders ?? []).map(w => String(w.id)), asset: (manifest.assets ?? []).map(String), count: (manifest.counts ?? []).map(String),
  };
  for (const c of Object.keys(named)) {
    const missing = [...new Set(named[c])].filter(id => !held[c].has(id));
    for (let i = 0; i < missing.length; i += 200) {
      const r = await call('POST', '/api/v1/mobile/sync/fetch', { body: { collection: c, ids: missing.slice(i, i + 200) } });
      rows.push({ ...strip(r), items: r.json?.items?.length ?? 0 });
      for (const it of r.json?.items ?? []) if (it?.id) held[c].add(String(it.id));
    }
  }
  const cfg = await call('GET', '/api/v1/mobile/config');
  rows.push(strip(cfg));
  const wallS = (Date.now() - t0) / 1000;
  const out = {
    wallS: round(wallS, 2), requests: rows.length, reqBytes: sum(rows, 'reqBytes'), respWireBytes: sum(rows, 'respWireBytes'),
    bodyDecodedBytes: sum(rows, 'bodyDecodedBytes'), manifest: { bytes: m.respWireBytes, ms: round(m.ms), workOrders: manifest.workOrders?.length ?? 0, assets: manifest.assets?.length ?? 0,
      counts: manifest.counts?.length ?? 0, documents: manifest.documents?.length ?? 0, sds: manifest.sds?.length ?? 0, horizonDays: manifest.horizonDays },
    perCollection, at5Mbps: linkTime(rows, 5e6), at1Mbps: linkTime(rows, 1e6), encodings: [...new Set(rows.map(r => r.encoding))], rows,
  };
  log(`${name}: ${out.requests} requests, ${fmtBytes(out.respWireBytes)} in, wall ${out.wallS} s, at 5 Mbps ${out.at5Mbps.totalS} s`);
  return { out, manifest };
}

async function cataloguePull(storerooms) {
  const per = [];
  for (const room of storerooms) {
    const rows = []; let cursor = null; let items = 0;
    for (let page = 0; page < 200; page++) {
      const r = await call('GET', `/api/v1/mobile/sync/catalogue?storeroomId=${room.id}${cursor ? `&cursor=${cursor}` : ''}`);
      rows.push(strip(r));
      if (r.status !== 200) { results.errors.push(`catalogue ${room.code} answered ${r.status}`); break; }
      items += r.json?.items?.length ?? 0;
      cursor = r.json?.cursor;
      if (!cursor) break;
    }
    per.push({ storeroom: room.code, pages: rows.length, items, bytes: sum(rows, 'respWireBytes'), serverMs: round(sum(rows, 'ms')), at5Mbps: linkTime(rows, 5e6) });
    log(`catalogue ${room.code}: ${items} parts in ${rows.length} pages, ${fmtBytes(sum(rows, 'respWireBytes'))}`);
  }
  return per;
}

// ------------------------------------------------------------------------------------------------ queued ops (client-side, replayed one at a time)

async function sendOp(op) {
  return call(op.method, op.path, { body: op.body, headers: { 'X-Client-Operation-Id': op.opId, 'X-Client-Time': op.clientTime } });
}

// K8-137 fix (disclosed; overseer run 2026-11-14): the first pass sent the 2000 ops back to back and never honoured a 429, so
// 515 ops, the replay and every reconcile call were answered 429 by the server's rate limit and were reported as if they were
// measurements. The app's queue never skips a server Retry-After (mobile/src/sync/engine.ts), so the measurer now does the
// same: on a 429 it waits the Retry-After seconds (1 s when absent, at most 300 s) and sends the SAME op again (same id, so
// idempotent). Every 429 exchange keeps its bytes and server time in the slice, and the wait is added to the slice's link time.
async function honouringRetryAfter(send) {
  const rows = []; let waitedMs = 0; let n429 = 0;
  for (let attempt = 0; ; attempt++) {
    const r = await send();
    rows.push(strip(r));
    if (r.status !== 429 || attempt >= 50) return { final: r, rows, waitedMs, n429 };
    n429++;
    const ra = Number(r.retryAfter);
    const ms = Math.min(300_000, Math.max(0, Number.isFinite(ra) && ra >= 0 ? ra * 1000 : 1000));
    waitedMs += ms; await sleep(ms);
  }
}
function sliceOf(entries, bps) {
  const rows = entries.flatMap(e => e.rows);
  const waitS = sum(entries, 'waitedMs') / 1000;
  const lt = linkTime(rows, bps);
  return { n: entries.length, serverS: round(sum(rows, 'ms') / 1000, 2), at1Mbps: { ...lt, waitS: round(waitS, 2), totalS: round(lt.totalS + waitS, 2) },
    meanMs: round(sum(rows, 'ms') / Math.max(1, entries.length)), n429: sum(entries, 'n429') };
}

async function changeSet(manifest) {
  const orders = (manifest.workOrders ?? []).filter(w => ['approved', 'planned', 'scheduled'].includes(w.status)).slice(0, args.changeSet);
  const rows = [];
  for (const w of orders) {
    const now = new Date().toISOString();
    const start = { opId: uuidv7(), method: 'POST', path: `/api/v1/work-orders/${w.id}/transitions`, body: { transition: 'start', rowVersion: w.rowVersion, occurredAt: now }, clientTime: now };
    const time = { opId: uuidv7(), method: 'POST', path: `/api/v1/work-orders/${w.id}/time`, body: { id: uuidv7(), occurredAt: now, hours: 0.5, note: 'PF8 change set (MR8-27)' }, clientTime: now };
    for (const op of [start, time]) {
      const r = await sendOp(op);
      rows.push({ ...strip(r), kind: op.path.endsWith('/time') ? 'time_entry' : 'start' });
    }
  }
  const byKind = {};
  for (const r of rows) { const k = `${r.kind} ${r.status}`; byKind[k] = (byKind[k] ?? 0) + 1; }
  log(`change set: ${orders.length} orders, ${rows.length} ops (${Object.entries(byKind).map(([k, v]) => `${k}: ${v}`).join(', ')})`);
  return { orders: orders.length, ops: rows.length, outcomes: byKind, serverMs: round(sum(rows, 'ms')) };
}

function opsFixture(manifest) {
  const orders = (manifest.workOrders ?? []).map(w => w.id);
  if (orders.length === 0) throw new Error('the manifest named no work orders; the fixture needs the assigned orders');
  const ops = [];
  for (let i = 0; i < args.pushTotal; i++) {
    const at = new Date(Date.now() - (args.pushTotal - i) * 5_000).toISOString(); // queued 5 s apart over the last hours, oldest first
    const id = uuidv7();
    ops.push({
      opId: uuidv7(), kind: 'comment', method: 'POST', path: `/api/v1/work-orders/${orders[i % orders.length]}/comments`, clientTime: at,
      body: { id, body: `PF8 queued note ${i + 1}: checked the unit, readings normal, no leaks found; follow-up not needed. (MR8-27 fixture)`, visibility: 'internal' },
    });
  }
  const f = path.join(args.outDir, 'run8_queued_ops.json');
  fs.writeFileSync(f, JSON.stringify(ops, null, 1));
  log(`queued-ops fixture: ${ops.length} comment ops over ${orders.length} orders -> ${f}`);
  return ops;
}

async function pushOps(ops) {
  const timed = []; const rest = []; const statuses = {}; let total429 = 0; let totalWaitMs = 0;
  const t0 = Date.now();
  for (let i = 0; i < ops.length; i++) {
    const e = await honouringRetryAfter(() => sendOp(ops[i]));
    statuses[e.final.status] = (statuses[e.final.status] ?? 0) + 1;
    total429 += e.n429; totalWaitMs += e.waitedMs;
    (i < args.pushTimed ? timed : rest).push({ rows: e.rows, waitedMs: e.waitedMs, n429: e.n429 });
    if (i === args.pushTimed - 1) log(`first ${args.pushTimed} ops: ${sliceOf(timed, 1e6).serverS} s server time, ${sum(timed, 'n429')} answers 429`);
  }
  const last = rest.slice(-args.pushTimed);
  // a replay of the first timed op: same id and payload answers the original (Idempotent-Replayed), nothing new is written
  const replayE = ops.length > 0 ? await honouringRetryAfter(() => sendOp(ops[0])) : null;
  const replay = replayE ? { ...strip(replayE.final), n429: replayE.n429 } : null;
  const reconcile = [];
  for (let i = 0; i < ops.length; i += 500) {
    const e = await honouringRetryAfter(() => call('POST', '/api/v1/mobile/sync/reconcile', { body: { opIds: ops.slice(i, i + 500).map(o => o.opId) } }));
    const r = { ...e.final, n429: e.n429 };
    const states = {};
    for (const it of r.json?.items ?? []) states[it.state] = (states[it.state] ?? 0) + 1;
    reconcile.push({ ...strip(r), states });
  }
  return {
    total: ops.length, statuses, wallS: round((Date.now() - t0) / 1000, 2),
    total429, totalWaitS: round(totalWaitMs / 1000, 2),
    firstTimed: sliceOf(timed, 1e6),
    lastTimed: last.length ? sliceOf(last, 1e6) : null,
    replay: replay ? { status: replay.status, ms: round(replay.ms), n429: replay.n429 } : null,
    reconcile: reconcile.map(r => ({ status: r.status, ms: round(r.ms), states: r.states, respBytes: r.respWireBytes, n429: r.n429 })),
  };
}

// ------------------------------------------------------------------------------------------------ EXPLAIN (AC3)

function walk(node, fn, depth = 0) { fn(node, depth); for (const c of node.Plans ?? []) walk(c, fn, depth + 1); }

function explain() {
  const sql = fs.readFileSync(path.join(here, 'run8-explain.sql'), 'utf8');
  const r = psql(sql, sqlVars);
  const parts = r.out.split(/^@@Q /m).slice(1);
  const queries = [];
  for (const part of parts) {
    const nl = part.indexOf('\n');
    const name = part.slice(0, nl).trim();
    const body = part.slice(nl + 1).split(/^@@END/m)[0].trim();
    try {
      const plan = JSON.parse(body)[0];
      const seq = []; const idx = []; const lines = [];
      walk(plan.Plan, (n, d) => {
        const rel = n['Relation Name'] ? ` on ${n.Schema ?? 'app'}.${n['Relation Name']}` : '';
        const ix = n['Index Name'] ? ` using ${n['Index Name']}` : '';
        lines.push(`${'  '.repeat(d)}${n['Node Type']}${rel}${ix} (rows ${n['Actual Rows']} x${n['Actual Loops']}, ${round(n['Actual Total Time'], 3)} ms${n['Rows Removed by Filter'] ? `, removed by filter ${n['Rows Removed by Filter']}` : ''})`);
        if (n['Node Type'] === 'Seq Scan') seq.push({ relation: n['Relation Name'], rows: n['Actual Rows'], loops: n['Actual Loops'], removed: n['Rows Removed by Filter'] ?? 0, filter: n.Filter ?? '' });
        if (n['Index Name']) idx.push(n['Index Name']);
      });
      queries.push({ name, executionMs: round(plan['Execution Time'], 3), planningMs: round(plan['Planning Time'], 3), seqScans: seq, indexes: [...new Set(idx)], tree: lines,
        sharedHit: plan.Plan['Shared Hit Blocks'] ?? 0, sharedRead: plan.Plan['Shared Read Blocks'] ?? 0 });
    } catch (e) {
      queries.push({ name, error: `plan not parsed: ${e.message}` });
    }
  }
  const relations = [...new Set(queries.flatMap(q => (q.seqScans ?? []).map(s => s.relation)))];
  let indexes = [];
  if (relations.length > 0) {
    const list = relations.map(t => `'${t.replace(/[^a-z0-9_]/g, '')}'`).join(',');
    // ::jsonb prints each answer on ONE line (json_agg output breaks lines between elements)
    const ir = psql(`SELECT coalesce(json_agg(json_build_object('table', tablename, 'index', indexname, 'def', indexdef) ORDER BY tablename, indexname), '[]'::json)::jsonb
                       FROM pg_indexes WHERE schemaname = 'app' AND tablename IN (${list});
                     SELECT coalesce(json_agg(json_build_object('table', c.relname, 'rows', c.reltuples::bigint, 'bytes', pg_total_relation_size(c.oid))), '[]'::json)::jsonb
                       FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = 'app' AND c.relname IN (${list});`);
    const [ix, sizes] = ir.out.trim().split('\n').filter(Boolean).map(l => JSON.parse(l));
    indexes = relations.map(t => {
      const defs = ix.filter(x => x.table === t);
      const size = sizes.find(s => s.table === t) ?? {};
      return { table: t, rowsEstimate: size.rows, bytes: size.bytes, hasOrgUpdatedId: defs.some(d => /\(org_id, updated_at, id\)/.test(d.def)), indexes: defs.map(d => d.def) };
    });
  }
  log(`explain: ${queries.length} queries, seq scans on ${relations.join(', ') || 'none'}`);
  return { psqlMs: r.ms, queries, seqScanRelations: indexes };
}

// ------------------------------------------------------------------------------------------------ report

function verdict(ok) { return ok ? 'MET' : 'MISSED'; }

function writeReport(R) {
  const L = [];
  const fd = R.phases.firstDownload; const delta = R.phases.delta; const push = R.phases.push; const idle = R.phases.idle; const settle = R.phases.settle;
  const t1 = fd ? fd.at5Mbps.totalS < 60 : null;
  const dailyBytes = delta && idle ? idle.respWireBytes * args.passesPerDay + Math.max(0, delta.respWireBytes - idle.respWireBytes) + idle.reqBytes * args.passesPerDay : null;
  const t2 = delta ? delta.respWireBytes < 10e6 && (dailyBytes === null || dailyBytes < 10e6) : null;
  const t3 = push?.firstTimed ? push.firstTimed.at1Mbps.totalS < 60 : null;
  R.targets = { firstDownloadMet: t1, dailyDeltaMet: t2, hundredOpsMet: t3, dailyBytesEstimate: dailyBytes };
  L.push('# MR8-27 performance pass - measured numbers (Run 8)', '');
  L.push(`Generated by \`scripts/perf/run8-measure.mjs\` on ${R.finished} (started ${R.started}). Raw data: \`${path.basename(R.rawFile)}\` beside this file.`);
  L.push('A missed target is recorded and carried, not hidden, and does not stop the run (ruling R8-57).', '');
  L.push('## Targets (Addendum 7.1, X2; to confirm)', '', '| Target | Measured | Method | Result |', '|---|---|---|---|');
  if (fd) L.push(`| First download under 60 s at 5 Mbps | ${fd.at5Mbps.totalS} s (${fmtBytes(fd.at5Mbps.bytes)} both ways, ${fd.requests} requests) | server time on the loopback ${fd.at5Mbps.serverS} s + bytes x 8 / 5e6 = ${fd.at5Mbps.transferS} s${args.rttMs ? ` + RTT ${args.rttMs} ms x requests = ${fd.at5Mbps.rttS} s` : ''} | ${verdict(t1)} |`);
  else L.push('| First download under 60 s at 5 Mbps | not measured | see Errors | NOT MEASURED |');
  if (delta) L.push(`| Daily delta under 10 MB excluding photos and documents | pass after the change set ${fmtBytes(delta.respWireBytes)}; day estimate ${fmtBytes(dailyBytes ?? 0)} | ${args.passesPerDay} passes a day x the idle pass (${fmtBytes(idle?.respWireBytes ?? 0)} in) + the change set's extra; no file bytes (the generated set holds no documents or photos) | ${verdict(t2)} |`);
  else L.push('| Daily delta under 10 MB | not measured | see Errors | NOT MEASURED |');
  if (push?.firstTimed) L.push(`| 100 ops under 60 s at 1 Mbps | ${push.firstTimed.at1Mbps.totalS} s (${push.firstTimed.n} ops, ${fmtBytes(push.firstTimed.at1Mbps.bytes)} both ways) | server time ${push.firstTimed.at1Mbps.serverS} s + bytes x 8 / 1e6 = ${push.firstTimed.at1Mbps.transferS} s + Retry-After wait ${push.firstTimed.at1Mbps.waitS ?? 0} s (${push.firstTimed.n429 ?? 0} answers 429); one op at a time through the existing route (D9) | ${verdict(t3)} |`);
  else L.push('| 100 ops under 60 s at 1 Mbps | not measured | see Errors | NOT MEASURED |');
  L.push('', 'Real link throttling was not used: the link times are computed from the measured bytes (request line, headers and body both ways, as sent; the API answers without compression unless the encodings below say otherwise) and the measured server time of each request on the loopback, one request at a time over one kept-alive connection (the app\'s queue).', '');

  L.push('## Machine state', '', '| When | Free memory | CPU busy | Database container | Git head |', '|---|---|---|---|---|');
  for (const s of R.machine) L.push(`| ${s.label} (${s.at}) | ${s.freeMemGB} of ${s.totalMemGB} GB | ${s.cpuBusyPct} % | ${s.dbContainer} | ${s.gitHead.slice(0, 12)} (${s.gitBranch}${s.gitDirty ? ', dirty' : ''}) |`);
  const m0 = R.machine[0];
  if (m0) L.push('', `${m0.platform}; ${m0.cpu}; Node ${m0.node}. API ${args.api} (the Developer's Run 8 stack, a Debug build unless the Developer says otherwise); database ${args.db} in container ${args.container}${R.dbBefore ? ` (${R.dbBefore.pg_version?.split(',')[0]})` : ''}. Other processes on the machine were not stopped; the free memory column shows what they left.`);

  L.push('', '## Generated data set (organization ' + args.org + ', technician ' + args.email + ')', '');
  if (R.dbBefore) {
    const d = R.dbBefore;
    L.push('| Volume assumption | Asked | In the database before the measurement |', '|---|---|---|');
    L.push(`| Assigned open work orders | 200 | ${d.open_assigned_orders} |`, `| Assets | 300 | ${d.assets} |`, `| Parts across the user's storerooms | 25 000 | ${d.parts_stocked_in_pf8_rooms} (organization parts ${d.parts}) |`);
    L.push(`| Queued ops | 2 000 | ${args.skipPush ? 'not pushed (-SkipPush)' : `${args.pushTotal} generated as a fixture and pushed (below)`} |`, `| Devices | 500 | ${d.devices} |`);
    L.push('', `PF8-tagged rows outside the perf organization: ${d.pf8_rows_outside_perf_org} (must be 0). Database size ${fmtBytes(Number(d.db_bytes))}. Generator: \`Wrenchwell.Tools seed-perf\` through \`scripts/perf/run8-scale.ps1\` (product services and imports; devices as registry rows).`);
  }

  if (fd) {
    L.push('', '## First download (empty device)', '', `Method: the app's pull (mobile/src/sync/runtime.ts pullAsync) replayed request for request: manifest, /sync/changes per collection until a short page (page size ${args.pageSize}), /sync/fetch for ids the manifest names and the pull did not bring, /mobile/config. Wall time ${fd.wallS} s for ${fd.requests} requests; response bytes ${fmtBytes(fd.respWireBytes)} (decoded ${fmtBytes(fd.bodyDecodedBytes)}), request bytes ${fmtBytes(fd.reqBytes)}; encodings ${fd.encodings.join(', ')}.`, '');
    L.push(`Manifest: ${fmtBytes(fd.manifest.bytes)}, ${fd.manifest.ms} ms; ${fd.manifest.workOrders} orders, ${fd.manifest.assets} asset ids, ${fd.manifest.counts} count ids, ${fd.manifest.documents} documents, ${fd.manifest.sds} SDS refs, horizon ${fd.manifest.horizonDays} days.`, '');
    L.push('| Collection | Requests | Items | Bytes in | Server time | Per item |', '|---|---|---|---|---|---|');
    for (const [c, v] of Object.entries(fd.perCollection)) L.push(`| ${c} | ${v.requests} | ${v.items} | ${fmtBytes(v.bytes)} | ${v.serverMs} ms | ${v.items ? round(v.serverMs / v.items, 2) : '-'} ms |`);
    L.push('', 'The asset pages carry the Asset screen detail read as the caller one asset at a time (K8-103, the W5b asset-detail cost): the asset row\'s per-item time above is that cost.');
    L.push('', `At 1 Mbps the same first download would take ${fd.at1Mbps.totalS} s.`);
  }
  if (R.phases.catalogue) {
    L.push('', '## Parts catalogue (informational)', '', 'The app\'s pull does not call /sync/catalogue today (parts reach the device on the orders\' part lines); this is what a full catalogue of each perf storeroom would add.', '', '| Storeroom | Pages | Parts | Bytes in | Server time | At 5 Mbps |', '|---|---|---|---|---|---|');
    for (const c of R.phases.catalogue) L.push(`| ${c.storeroom} | ${c.pages} | ${c.items} | ${fmtBytes(c.bytes)} | ${c.serverMs} ms | ${c.at5Mbps.totalS} s |`);
    if (fd) { const all = fd.at5Mbps.totalS + R.phases.catalogue.reduce((n, c) => n + c.at5Mbps.totalS, 0); L.push('', `First download plus both catalogues at 5 Mbps: ${round(all, 2)} s (${verdict(all < 60)} against 60 s, for reference only).`); }
  }
  if (settle || idle || delta) {
    L.push('', '## Delta', '', `Method: after the first download, a settle pass (the one 2-minute overlap re-delivery the cursor arms after a drain, MR8-13-AC4), an idle pass (nothing changed), then a change set of ${R.phases.changeSet?.orders ?? 0} orders through the queue routes (start transition + a 0.5 h time entry each; outcomes ${JSON.stringify(R.phases.changeSet?.outcomes ?? {})}), then the delta pass. Every pass is the full pull (the app asks for the manifest on every pass).`, '');
    L.push('| Pass | Requests | Bytes in | Bytes out | Server time | At 5 Mbps |', '|---|---|---|---|---|---|');
    for (const [n, p] of [['settle', settle], ['idle', idle], ['after the change set', delta]]) if (p) L.push(`| ${n} | ${p.requests} | ${fmtBytes(p.respWireBytes)} | ${fmtBytes(p.reqBytes)} | ${round(p.at5Mbps.serverS, 2)} s | ${p.at5Mbps.totalS} s |`);
    if (delta) L.push('', `Changed rows in the delta pass: ${Object.entries(delta.perCollection).map(([c, v]) => `${c} ${v.items}`).join(', ')}. Day estimate: ${args.passesPerDay} passes a day (an assumption: every 15 minutes over an 8-hour shift) x the idle pass + the change set's extra = ${fmtBytes(dailyBytes ?? 0)}.`);
  }
  if (push) {
    L.push('', '## Queued ops (push)', '', `Method: a fixture of ${push.total} client-side ops (comments on the assigned orders, each with its client UUIDv7 id, X-Client-Operation-Id and X-Client-Time; \`run8_queued_ops.json\`) replayed one at a time through POST /api/v1/work-orders/{id}/comments, as the queue does (D9: no batch endpoint). Final statuses: ${JSON.stringify(push.statuses)}; wall ${push.wallS} s. Rate limit: ${push.total429 ?? 0} answers were 429 and were re-sent after the server's Retry-After, as the queue does (${push.totalWaitS ?? 0} s waited in all); each slice below counts its 429 exchanges' bytes and server time and adds its wait to the link time.`, '');
    L.push('| Slice | Ops | 429 answers | Server time | Retry-After wait | Mean per op | Bytes both ways | At 1 Mbps (incl. wait) |', '|---|---|---|---|---|---|---|---|');
    L.push(`| first ${push.firstTimed.n} (empty idempotency history) | ${push.firstTimed.n} | ${push.firstTimed.n429 ?? 0} | ${push.firstTimed.serverS} s | ${push.firstTimed.at1Mbps.waitS ?? 0} s | ${push.firstTimed.meanMs} ms | ${fmtBytes(push.firstTimed.at1Mbps.bytes)} | ${push.firstTimed.at1Mbps.totalS} s |`);
    if (push.lastTimed) L.push(`| last ${push.lastTimed.n} (after ${push.total - push.lastTimed.n} ops) | ${push.lastTimed.n} | ${push.lastTimed.n429 ?? 0} | ${push.lastTimed.serverS} s | ${push.lastTimed.at1Mbps.waitS ?? 0} s | ${push.lastTimed.meanMs} ms | ${fmtBytes(push.lastTimed.at1Mbps.bytes)} | ${push.lastTimed.at1Mbps.totalS} s |`);
    if (push.replay) L.push('', `Replay of the first op (same id and payload): HTTP ${push.replay.status} in ${push.replay.ms} ms (after ${push.replay.n429 ?? 0} answers 429).`);
    L.push('', `Reconcile (${push.reconcile.length} calls of up to 500 ids): ${push.reconcile.map(r => `${r.status} ${r.ms} ms ${JSON.stringify(r.states)}${r.n429 ? ` (after ${r.n429} x 429)` : ''}`).join('; ')}.`);
  }
  if (R.dbBefore && R.dbAfter) {
    const a = R.dbBefore, b = R.dbAfter;
    L.push('', '## Idempotency table growth (app.idempotency_key)', '', '| | Rows (all orgs) | Rows (perf org) | Rows (technician) | Table | Indexes | Total |', '|---|---|---|---|---|---|---|');
    L.push(`| before | ${a.idem_rows_all} | ${a.idem_rows_org} | ${a.idem_rows_tech} | ${fmtBytes(Number(a.idem_table_bytes))} | ${fmtBytes(Number(a.idem_index_bytes))} | ${fmtBytes(Number(a.idem_total_bytes))} |`);
    L.push(`| after | ${b.idem_rows_all} | ${b.idem_rows_org} | ${b.idem_rows_tech} | ${fmtBytes(Number(b.idem_table_bytes))} | ${fmtBytes(Number(b.idem_index_bytes))} | ${fmtBytes(Number(b.idem_total_bytes))} |`);
    const dr = b.idem_rows_org - a.idem_rows_org; const dbytes = Number(b.idem_total_bytes) - Number(a.idem_total_bytes);
    L.push('', `Growth: ${dr} rows, ${fmtBytes(dbytes)} (${dr > 0 ? fmtBytes(Math.round(dbytes / dr)) : '-'} per op including indexes; mean row ${b.idem_avg_row_bytes} B). Keys are kept for the rule idempotency.key_retention_hours (72 h by default) - the growth is bounded by the ops of that window.`);
  }
  if (R.phases.explain) {
    const ex = R.phases.explain;
    L.push('', '## Manifest and feed query plans (AC3)', '', 'Method: `scripts/perf/run8-explain.sql`, EXPLAIN (ANALYZE, BUFFERS) as the application role ww_app in the perf organization\'s tenant context (row-level security applies), after ANALYZE. The SQL is the hand-written equivalent of the EF LINQ (the work order stamp aggregate is verbatim). The change feed\'s keyset paging runs in memory over these results (MobileSyncService.ChangesAsync), so it has no SQL plan of its own.', '');
    L.push('| Query | Execution | Planning | Seq scans (relation: rows returned / removed by filter) | Indexes used |', '|---|---|---|---|---|');
    for (const q of ex.queries) L.push(q.error ? `| ${q.name} | ${q.error} | | | |` : `| ${q.name} | ${q.executionMs} ms | ${q.planningMs} ms | ${q.seqScans.map(s => `${s.relation}: ${s.rows}x${s.loops} / ${s.removed}`).join('; ') || 'none'} | ${q.indexes.join(', ') || '-'} |`);
    L.push('', '### Index decision list (AC3)', '', 'Every relation a manifest or feed query seq-scans, for the (org_id, updated_at, id) decision: add the index in a later M2xx migration, or record the skip with this plan. A seq scan of a small table is the planner\'s cheaper choice and is not by itself a defect.', '');
    L.push('| Relation | Rows (estimate) | Size | Has (org_id, updated_at, id) | Existing indexes | Decision |', '|---|---|---|---|---|---|');
    for (const r of ex.seqScanRelations) L.push(`| app.${r.table} | ${r.rowsEstimate} | ${fmtBytes(Number(r.bytes ?? 0))} | ${r.hasOrgUpdatedId ? 'yes' : 'no'} | ${r.indexes.map(d => d.replace(/^CREATE (UNIQUE )?INDEX /, '').replace(/ ON app\.\w+ USING btree/, '')).join('<br>') || 'none'} | to decide (Developer / Orchestrator) |`);
    if (ex.seqScanRelations.length === 0) L.push('| (none) | | | | | no collection query seq-scans: no index is needed for AC3 |');
    L.push('', '<details><summary>Plan trees</summary>', '');
    for (const q of ex.queries) if (!q.error) L.push(`**${q.name}** (${q.executionMs} ms, shared hit ${q.sharedHit}, read ${q.sharedRead})`, '```', ...q.tree, '```');
    L.push('</details>');
  }
  L.push('', '## Not measured or limits', '');
  L.push('- Real link throttling (no traffic shaper on this machine): link times are computed (method above).');
  L.push('- Document and photo downloads: the generated set has no documents or photos, so the file part of the pull (downloadFilesAsync) moved nothing; the delta target excludes them by definition.');
  L.push('- The queued-op mix is comments only (the lightest common op); step results, meter readings, part issues and signatures cost more per op and are not in this fixture.');
  L.push('- Load at 100 concurrent devices is out of scope (MR8-27). One device, one request at a time.');
  L.push('- The 500 devices are registry rows of installs that never signed in; they size the registry, not 500 concurrent syncs.');
  if (R.errors.length) { L.push('', '## Errors', ''); for (const e of R.errors) L.push(`- ${e}`); }
  fs.writeFileSync(args.report, L.join('\n') + '\n', 'utf8');
}

// ------------------------------------------------------------------------------------------------ main

async function phase(name, fn) {
  try { return await fn(); } catch (e) { results.errors.push(`${name}: ${e.message}`); log(`ERROR ${name}: ${e.message}`); return null; }
}

results.machine = [await machineState('before')];
results.dbBefore = await phase('database facts (before)', async () => dbFacts('before'));
await phase('sign-in', signIn);
if (session.access) {
  const first = await phase('first download', () => pullPass('first download'));
  results.phases.firstDownload = first?.out;
  if (!args.skipCatalogue && results.dbBefore?.storerooms?.length) results.phases.catalogue = await phase('catalogue', () => cataloguePull(results.dbBefore.storerooms));
  results.phases.settle = (await phase('settle pass', () => pullPass('settle pass')))?.out;
  results.phases.idle = (await phase('idle pass', () => pullPass('idle pass')))?.out;
  if (first?.manifest) results.phases.changeSet = await phase('change set', () => changeSet(first.manifest));
  results.phases.delta = (await phase('delta pass', () => pullPass('delta pass')))?.out;
  if (!args.skipPush && first?.manifest) {
    const ops = await phase('ops fixture', async () => opsFixture(first.manifest));
    if (ops) results.phases.push = await phase('push', () => pushOps(ops));
  }
}
results.dbAfter = await phase('database facts (after)', async () => dbFacts('after'));
if (!args.skipExplain) results.phases.explain = await phase('explain', async () => explain());
results.machine.push(await machineState('after'));
results.finished = new Date().toISOString();
results.rawFile = path.join(args.outDir, 'MR8-27_raw.json');
delete results.held;
for (const p of ['firstDownload', 'settle', 'idle', 'delta']) if (results.phases[p]) results.phases[p].rows = results.phases[p].rows.map(r => ({ ...r }));
await phase('report', async () => writeReport(results));
fs.writeFileSync(results.rawFile, JSON.stringify(results, null, 1));
agent.destroy();
log(`report: ${args.report}`);
log(`targets: first download ${results.targets?.firstDownloadMet}, daily delta ${results.targets?.dailyDeltaMet}, 100 ops ${results.targets?.hundredOpsMet}; errors ${results.errors.length}`);
process.exit(results.errors.length > 0 ? 2 : 0);
