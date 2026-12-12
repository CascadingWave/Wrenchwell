// Run 18 Gate 4 orchestrator review, second and last fix round (item B): deploy/Caddyfile in edge mode, adapted to JSON by the real Caddy
// binary (no network: `caddy adapt` only parses and prints; nothing listens, nothing is fetched). QA red first, tests only.
//   node --test scripts/ops/tests/caddy-edge-orch2-r18.test.mjs
// Caddy is looked for under %LOCALAPPDATA%\ww-run18-tools\caddy (caddy.exe, searched recursively), or WW_CADDY_EXE when set; missing -> the
// test FAILS with a clear message (never skipped). Edge mode and its environment are selected the way dev_scratch\caddy_edge_probe.mjs does
// (WW_TLS_MODE=edge plus FAKE values for every placeholder).
// What is checked on the adapted JSON, in the edge server (the one listening on :8080):
//   1. both 403 static_response routes (the @foreign and @nokey gates) come before the route holding the /api/* reverse_proxy;
//   2. that reverse_proxy sets the request header Host to "{http.reverse_proxy.upstream.hostport}" (Caddyfile: header_up Host {upstream_hostport}).
// Control: the same assertions over a planted JSON (good form passes; the Host header missing and a gate after /api/* are reported).
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { existsSync, readdirSync, statSync, mkdtempSync, rmSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { tmpdir } from 'node:os';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const repo = resolve(here, '..', '..', '..');
const HOST_VALUE = '{http.reverse_proxy.upstream.hostport}';

function findCaddy() {
  if (process.env.WW_CADDY_EXE && existsSync(process.env.WW_CADDY_EXE)) return process.env.WW_CADDY_EXE;
  const root = join(process.env.LOCALAPPDATA ?? '', 'ww-run18-tools', 'caddy');
  const name = process.platform === 'win32' ? 'caddy.exe' : 'caddy';
  const stack = existsSync(root) ? [root] : [];
  while (stack.length > 0) {
    const dir = stack.pop();
    for (const entry of readdirSync(dir)) {
      const full = join(dir, entry);
      if (statSync(full).isDirectory()) stack.push(full);
      else if (entry.toLowerCase() === name) return full;
    }
  }
  return null;
}

function adaptEdge() {
  const caddy = findCaddy();
  assert.ok(caddy, `caddy not found: put caddy.exe under ${join(process.env.LOCALAPPDATA ?? '%LOCALAPPDATA%', 'ww-run18-tools', 'caddy')} (or set WW_CADDY_EXE); this test needs the real binary for "caddy adapt"`);
  const scratch = mkdtempSync(join(tmpdir(), 'ww-caddy-orch2-'));
  try {
    const env = {
      ...process.env,
      WW_TLS_MODE: 'edge', WW_PUBLIC_HOSTNAME: 'cmms.example.com', WW_PUBLIC_URL: 'https://cmms.example.com', WW_TLS_CERT_FILE: 'x.pem', WW_TLS_KEY_FILE: 'y.pem',
      WW_EDGE_FDID: '00000000-fake-fdid', WW_EDGE_KEY: 'fake-edge-key-0123456789', WW_EDGE_CLIENT_IP_HEADER: 'X-Azure-ClientIP', WW_API_UPSTREAM: '127.0.0.1:5472',
      XDG_DATA_HOME: scratch, XDG_CONFIG_HOME: scratch,
    };
    const r = spawnSync(caddy, ['adapt', '--config', join(repo, 'deploy', 'Caddyfile'), '--adapter', 'caddyfile'], { env, encoding: 'utf8', timeout: 60000 });
    assert.equal(r.status, 0, `caddy adapt failed (exit ${r.status}): ${(r.stderr ?? '').split('\n').slice(-5).join('\n')}`);
    return JSON.parse(r.stdout);
  } finally {
    rmSync(scratch, { recursive: true, force: true });
  }
}

/** Every handler object below a value (depth first). */
function handlers(value, out = []) {
  if (Array.isArray(value)) { for (const v of value) handlers(v, out); return out; }
  if (value && typeof value === 'object') {
    if (typeof value.handler === 'string') out.push(value);
    for (const v of Object.values(value)) handlers(v, out);
  }
  return out;
}

/** Problems (empty = fine) of the adapted config's edge server. */
export function edgeProblems(config) {
  const servers = config?.apps?.http?.servers ?? {};
  const edge = Object.entries(servers).find(([, s]) => (s.listen ?? []).some((l) => /:8080$/.test(l)));
  if (!edge) return ['no server listening on :8080 (the edge server)'];
  const routes = edge[1].routes ?? [];
  const problems = [];
  const gates = routes.map((r, i) => (handlers(r).some((h) => h.handler === 'static_response' && h.status_code === 403) ? i : -1)).filter((i) => i >= 0);
  const api = routes.findIndex((r) => handlers(r).some((h) => h.handler === 'reverse_proxy'));
  if (api < 0) return ['the edge server has no route holding a reverse_proxy (/api/*)'];
  if (gates.length < 2) problems.push(`expected two 403 static_response routes (@foreign, @nokey) in the edge server, found ${gates.length}`);
  for (const g of gates) if (g > api) problems.push(`a 403 gate route (index ${g}) comes after the /api/* reverse_proxy route (index ${api})`);
  const proxies = handlers(routes[api]).filter((h) => h.handler === 'reverse_proxy');
  for (const p of proxies) {
    const host = p.headers?.request?.set?.Host;
    if (!(Array.isArray(host) && host.length === 1 && host[0] === HOST_VALUE)) {
      problems.push(`the /api/* reverse_proxy does not set request header Host to ${HOST_VALUE} (got ${JSON.stringify(host ?? null)})`);
    }
  }
  return problems;
}

const gate = (name) => ({ match: [{ expression: { name, expr: 'x' } }], handle: [{ handler: 'subroute', routes: [{ handle: [{ handler: 'static_response', status_code: 403 }] }] }] });
const apiRoute = (set) => ({ match: [{ path: ['/api/*'] }], handle: [{ handler: 'subroute', routes: [{ handle: [{ handler: 'reverse_proxy', headers: { request: { set } }, upstreams: [{ dial: 'x:1' }] }] }] }] });
const planted = (routes) => ({ apps: { http: { servers: { srv0: { listen: [':8080'], routes }, srv1: { listen: [':8443'], routes: [apiRoute({ Host: [HOST_VALUE] })] } } } } });

test('B control: the edge scanner passes the good form and reports a missing Host header and a gate after /api/*', () => {
  assert.deepEqual(edgeProblems(planted([gate('foreign'), gate('nokey'), apiRoute({ Host: [HOST_VALUE], 'X-Forwarded-Proto': ['https'] })])), []);
  const noHost = edgeProblems(planted([gate('foreign'), gate('nokey'), apiRoute({ 'X-Forwarded-Proto': ['https'] })]));
  assert.ok(noHost.some((p) => p.includes('Host')), JSON.stringify(noHost));
  const late = edgeProblems(planted([gate('foreign'), apiRoute({ Host: [HOST_VALUE] }), gate('nokey')]));
  assert.ok(late.some((p) => p.includes('comes after')), JSON.stringify(late));
});

test('B: deploy/Caddyfile in edge mode: the 403 gates come before /api/*, and its reverse_proxy sends Host = the upstream host:port', () => {
  const problems = edgeProblems(adaptEdge());
  assert.deepEqual(problems, []);
});
