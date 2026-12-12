// Run 17 Gate 4 fix loop, H2 (QA red first; tests only): scripts/serve-static.mjs, the dev and E2E static server of the production build, must
// send the security headers of the (security-headers) block of deploy/Caddyfile (read from that file: one source of truth) on every static and
// SPA-fallback answer; the /api proxy passes the API's own headers through unchanged.
//   node --test scripts/dev/tests/serve-static-headers-r17.test.mjs
// node:test + node:assert, Node built-ins only. The server under test is started on a free port from 47000-47999 (the script prints its
// configured port, so port 0 cannot be read back); never a reserved port. --root is a temp folder with an index.html and one asset; --api is a
// stub API on an ephemeral port started by this test. Only the child process this test started is stopped, by its handle.
// Expected red (HEAD 1ed17eb5): serveFile writes only content-type, cache-control and x-content-type-options, so Content-Security-Policy,
// X-Frame-Options and Referrer-Policy are absent on every static and fallback answer.
import { test, before, after } from 'node:test';
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { createServer, request } from 'node:http';
import { createServer as createNetServer } from 'node:net';
import { mkdtempSync, writeFileSync, readFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const repo = resolve(here, '..', '..', '..');
const script = join(repo, 'scripts', 'serve-static.mjs');
const caddyfile = join(repo, 'deploy', 'Caddyfile');

/** The header lines of the (security-headers) snippet of the Caddyfile: { name(lower) -> value }, plus the removed names (-Name). */
export function caddySecurityHeaders(text) {
  const start = text.indexOf('(security-headers)');
  assert.ok(start >= 0, 'deploy/Caddyfile has a (security-headers) snippet');
  const open = text.indexOf('{', start);
  let depth = 0;
  let end = open;
  for (let i = open; i < text.length; i++) {
    if (text[i] === '{') depth++;
    else if (text[i] === '}') { depth--; if (depth === 0) { end = i; break; } }
  }
  const set = {};
  const removed = [];
  for (const raw of text.slice(open + 1, end).split(/\r?\n/)) {
    const line = raw.trim();
    if (!line || line.startsWith('#') || line === 'header {' || line === '}') continue;
    const m = /^([A-Za-z0-9-]+)\s+"(.*)"$/.exec(line);
    if (m) set[m[1].toLowerCase()] = m[2];
    else if (/^-[A-Za-z0-9-]+$/.test(line)) removed.push(line.slice(1).toLowerCase());
  }
  return { set, removed };
}

const expected = caddySecurityHeaders(readFileSync(caddyfile, 'utf8'));

function portFree(port) {
  return new Promise((ok) => {
    const s = createNetServer();
    s.once('error', () => ok(false));
    s.listen(port, '127.0.0.1', () => s.close(() => ok(true)));
  });
}

async function freePort() {
  for (let i = 0; i < 200; i++) {
    const p = 47000 + Math.floor(Math.random() * 1000);
    if (await portFree(p)) return p;
  }
  throw new Error('no free port in 47000-47999');
}

function get(port, path) {
  return new Promise((ok, fail) => {
    const req = request({ hostname: '127.0.0.1', port, path, method: 'GET' }, (res) => {
      const chunks = [];
      res.on('data', (c) => chunks.push(c));
      res.on('end', () => ok({ status: res.statusCode, headers: res.headers, body: Buffer.concat(chunks).toString('utf8') }));
    });
    req.on('error', fail);
    req.end();
  });
}

let root;
let child;
let port;
let stubApi;
const stubCsp = "default-src 'none'; frame-ancestors 'none'";

before(async () => {
  root = mkdtempSync(join(tmpdir(), 'ww-r17-g4-h2-'));
  writeFileSync(join(root, 'index.html'), '<!doctype html><html><head><title>QA H2</title></head><body><app-root></app-root></body></html>');
  writeFileSync(join(root, 'main-QAH2TEST.js'), 'console.log("qa h2");');

  // a stub API (ephemeral port) that answers with its own headers: the proxy must pass them through
  stubApi = createServer((req, res) => {
    // Gate 4 self-close R2 (CR2-8, disclosed fixture edit): /api/v1/qa-bare answers with no security headers of its own
    if (req.url?.startsWith('/api/v1/qa-bare')) {
      res.writeHead(200, { 'content-type': 'application/json', 'x-qa-stub': 'bare' });
      res.end('{"ok":true}');
      return;
    }
    res.writeHead(200, { 'content-type': 'application/json', 'cache-control': 'no-store', 'content-security-policy': stubCsp, 'x-qa-stub': 'api' });
    res.end('{"ok":true}');
  });
  await new Promise((ok) => stubApi.listen(0, '127.0.0.1', ok));
  const apiPort = stubApi.address().port;

  port = await freePort();
  child = spawn(process.execPath, [script, '--port', String(port), '--api', `http://127.0.0.1:${apiPort}`, '--root', root], { stdio: ['ignore', 'pipe', 'pipe'] });
  child.stdout.resume();
  child.stderr.resume();
  const deadline = Date.now() + 15000;
  for (;;) {
    try {
      const h = await get(port, '/healthz');
      if (h.status === 200) break;
    } catch { /* not listening yet */ }
    if (Date.now() > deadline) throw new Error(`serve-static did not answer /healthz on ${port} within 15 s`);
    await new Promise((r) => setTimeout(r, 100));
  }
});

after(async () => {
  if (child && child.exitCode === null) {
    const exited = new Promise((ok) => child.once('exit', ok));
    child.kill(); // only the child this test started, by its handle
    await exited;
  }
  if (stubApi) await new Promise((ok) => stubApi.close(ok));
  if (root) rmSync(root, { recursive: true, force: true });
});

function assertSecurityHeaders(res, what) {
  const h = res.headers;
  const csp = h['content-security-policy'];
  assert.equal(csp, expected.set['content-security-policy'], `${what}: Content-Security-Policy equals the Caddyfile value`);
  assert.match(csp ?? '', /frame-ancestors/, `${what}: the CSP carries frame-ancestors`);
  assert.equal(h['x-frame-options'], expected.set['x-frame-options'], `${what}: X-Frame-Options equals the Caddyfile value`);
  assert.equal(h['x-frame-options'], 'DENY', `${what}: X-Frame-Options DENY`);
  assert.equal(h['x-content-type-options'], expected.set['x-content-type-options'], `${what}: X-Content-Type-Options equals the Caddyfile value`);
  assert.equal(h['x-content-type-options'], 'nosniff', `${what}: X-Content-Type-Options nosniff`);
  assert.equal(h['referrer-policy'], expected.set['referrer-policy'], `${what}: Referrer-Policy equals the Caddyfile value`);
  const server = h.server;
  assert.ok(server === undefined || !/\d/.test(server), `${what}: no Server header with a version (got ${server})`);
}

test('H2_GIVEN_CaddyfileSecurityHeadersSnippet_WHEN_Parsed_THEN_TheFourHeadersAndServerRemovalArePresent (control: the source of truth exists)', () => {
  for (const name of ['content-security-policy', 'x-frame-options', 'x-content-type-options', 'referrer-policy']) {
    assert.ok(expected.set[name], `the Caddyfile (security-headers) snippet sets ${name}`);
  }
  assert.ok(expected.removed.includes('server'), 'the Caddyfile (security-headers) snippet removes Server');
});

test('H2_GIVEN_ServeStatic_WHEN_IndexRequested_THEN_CaddyfileSecurityHeadersSent', async () => {
  const res = await get(port, '/');
  assert.equal(res.status, 200);
  assertSecurityHeaders(res, 'GET /');
});

test('H2_GIVEN_ServeStatic_WHEN_StaticAssetRequested_THEN_CaddyfileSecurityHeadersSent', async () => {
  const res = await get(port, '/main-QAH2TEST.js');
  assert.equal(res.status, 200);
  assert.match(res.body, /qa h2/);
  assertSecurityHeaders(res, 'GET /main-QAH2TEST.js');
});

test('H2_GIVEN_ServeStatic_WHEN_ClientRouteFallsBackToAppShell_THEN_CaddyfileSecurityHeadersSent', async () => {
  const res = await get(port, '/work-orders/new');
  assert.equal(res.status, 200);
  assert.match(res.body, /app-root/, 'the SPA fallback answers the app shell');
  assertSecurityHeaders(res, 'GET /work-orders/new (SPA fallback)');
});

test('H2_GIVEN_ApiProxy_WHEN_ApiAnswers_THEN_ApiHeadersPassedThroughUnchanged (control)', async () => {
  const res = await get(port, '/api/v1/qa-h2');
  assert.equal(res.status, 200);
  assert.equal(res.headers['x-qa-stub'], 'api', 'the answer came from the stub API');
  assert.equal(res.headers['content-security-policy'], stubCsp, "the API's own CSP is passed through, not replaced");
  assert.equal(res.headers['cache-control'], 'no-store', "the API's own Cache-Control is passed through");
});

// Run 17 Gate 4 self-close review round 2 (QA red first; grounded at db1888f8), CR2-8: a proxied /api answer carries the Caddyfile security
// headers wherever the upstream did not set that header; the upstream's own values win (the control above stays green).
// Expected red (db1888f8): proxy() writes up.headers only, so an API answer without a CSP reaches the browser with none.
test('CR2_8_GIVEN_ApiAnswersWithoutSecurityHeaders_WHEN_Proxied_THEN_CaddyfileSecurityHeadersAdded', async () => {
  const res = await get(port, '/api/v1/qa-bare');
  assert.equal(res.status, 200);
  assert.equal(res.headers['x-qa-stub'], 'bare', 'the answer came from the stub API (no headers of its own)');
  assert.equal(res.headers['content-security-policy'], expected.set['content-security-policy'], 'the Caddyfile CSP is added');
  assert.equal(res.headers['x-frame-options'], 'DENY', 'X-Frame-Options DENY is added');
  assert.equal(res.headers['referrer-policy'], expected.set['referrer-policy'], 'the Caddyfile Referrer-Policy is added');
  assert.equal(res.headers['content-type'], 'application/json', "the API's own Content-Type is kept");
});
