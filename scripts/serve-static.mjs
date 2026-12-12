#!/usr/bin/env node
// Wrenchwell static web server for the local stack (decision D12): serves the Angular PRODUCTION build and proxies
// /api/* to the API host. Node built-ins only. This is never a framework dev server.
//   node scripts/serve-static.mjs --port 4400 --api http://127.0.0.1:5400 [--root frontend/dist/wrenchwell-web/browser] [--log <file>]
// GET /healthz answers 200 when the build is present (the launcher health-checks it before reporting ready).
import { createServer, request as httpRequest } from 'node:http';
import { createReadStream, existsSync, statSync, appendFileSync, readFileSync } from 'node:fs';
import { extname, join, normalize, resolve, sep } from 'node:path';
import { fileURLToPath } from 'node:url';

const args = Object.fromEntries(
  process.argv.slice(2).reduce((acc, a, i, all) => (a.startsWith('--') ? [...acc, [a.slice(2), all[i + 1]]] : acc), []),
);
const here = fileURLToPath(new URL('.', import.meta.url));
const port = Number(args.port ?? 4400);
const api = new URL(args.api ?? 'http://127.0.0.1:5400');
const root = resolve(args.root ?? join(here, '..', 'frontend', 'dist', 'wrenchwell-web', 'browser'));
const logFile = args.log;
const host = '127.0.0.1';

// Run 17 Gate 4 (H2): the static answers carry the SAME security headers as the packaged edge - read from the (security-headers) snippet of
// deploy/Caddyfile, the one source of truth - so the local stack and the E2E suites run under the real Content-Security-Policy. Name "value"
// lines are sent; -Name lines are removed names (Node sends no Server header anyway). A missing snippet stops the server: never a silent default.
const securityHeaders = (() => {
  const text = readFileSync(join(here, '..', 'deploy', 'Caddyfile'), 'utf8');
  const start = text.indexOf('(security-headers)');
  if (start < 0) throw new Error('deploy/Caddyfile has no (security-headers) snippet');
  // the snippet ends at the first line that is a lone closing brace
  const rest = text.slice(start);
  const block = rest.slice(0, rest.search(/\r?\n\}/));
  const out = {};
  for (const raw of block.split(/\r?\n/)) {
    const m = /^\s*([A-Za-z][A-Za-z0-9-]*)\s+"(.*)"\s*$/.exec(raw);
    if (m) out[m[1].toLowerCase()] = m[2];
  }
  if (!out['content-security-policy']) throw new Error('deploy/Caddyfile (security-headers) sets no Content-Security-Policy');
  return out;
})();

const types = {
  '.html': 'text/html; charset=utf-8', '.js': 'text/javascript; charset=utf-8', '.mjs': 'text/javascript; charset=utf-8',
  '.css': 'text/css; charset=utf-8', '.json': 'application/json', '.svg': 'image/svg+xml', '.png': 'image/png',
  '.ico': 'image/x-icon', '.woff2': 'font/woff2', '.wasm': 'application/wasm', '.webmanifest': 'application/manifest+json', '.txt': 'text/plain',
};

function log(line) {
  const text = `${new Date().toISOString()} ${line}\n`;
  if (!logFile) {
    process.stdout.write(text);
    return;
  }
  // the log lives on a synced folder: a transient lock (EBUSY) must never take the server down (R5 live run finding)
  try {
    appendFileSync(logFile, text);
  } catch (err) {
    process.stderr.write(`${text.trimEnd()} [log write failed: ${err?.code ?? err}]\n`);
  }
}

function proxy(req, res) {
  const headers = { ...req.headers, host: api.host, 'x-forwarded-host': req.headers.host ?? '', 'x-forwarded-proto': 'http' };
  // the API checks Origin against its own host: a same-origin request to this server is mapped to the API origin;
  // any other origin passes through unchanged and is refused by the API's CSRF check
  if (headers.origin && headers.origin === `http://${req.headers.host}`) headers.origin = `${api.protocol}//${api.host}`;
  const upstream = httpRequest({ hostname: api.hostname, port: api.port, path: req.url, method: req.method, headers }, (up) => {
    // Gate 4 review round 2 (CR2-8): as the Caddy edge does for every route, the snippet's headers are added where the API set none (API values win)
    const merged = { ...up.headers };
    for (const [k, v] of Object.entries(securityHeaders)) if (merged[k] === undefined) merged[k] = v;
    res.writeHead(up.statusCode ?? 502, merged);
    up.on('error', () => res.destroy());
    up.pipe(res);
  });
  upstream.on('error', () => {
    if (!res.headersSent) res.writeHead(502, { 'content-type': 'application/problem+json' });
    res.end(JSON.stringify({ type: 'urn:wrenchwell:problem:unavailable', title: 'Service unavailable', status: 502, detail: 'The service did not respond.' }));
  });
  req.on('error', () => upstream.destroy());
  req.pipe(upstream);
}

function serveFile(res, file, status = 200) {
  const ext = extname(file);
  const cache = ext === '.html' ? 'no-cache' : 'public, max-age=31536000, immutable';
  res.writeHead(status, { ...securityHeaders, 'content-type': types[ext] ?? 'application/octet-stream', 'cache-control': cache, 'x-content-type-options': 'nosniff' });
  const stream = createReadStream(file);
  stream.on('error', () => res.destroy());
  stream.pipe(res);
}

// paths are logged without query strings and with token-like segments (long, or containing a dot as in
// /invitation/{org}.{token}) replaced, so one-time links never reach the log (security observation 1)
function safePath(raw) {
  if (!raw) return '-';
  let p;
  try {
    p = new URL(raw, 'http://local').pathname;
  } catch {
    return '-';
  }
  return p.split('/').map((s) => (s.length >= 24 || (s.includes('.') && !/\.(js|css|png|svg|ico|woff2|json|txt|webmanifest|html)$/.test(s)) ? ':token' : s)).join('/');
}

const server = createServer((req, res) => {
  const started = Date.now();
  // page= is the screen that made the request (the Referer), used for per-page failed-request counts at Gate 4
  res.on('finish', () => log(`${req.method} ${safePath(req.url)} ${res.statusCode} ${Date.now() - started}ms page=${safePath(req.headers.referer)}`));
  const url = new URL(req.url ?? '/', 'http://local');
  if (url.pathname === '/healthz') {
    const ok = existsSync(join(root, 'index.html'));
    res.writeHead(ok ? 200 : 503, { 'content-type': 'application/json' });
    res.end(JSON.stringify({ status: ok ? 'healthy' : 'build missing' }));
    return;
  }
  if (url.pathname.startsWith('/api/')) {
    proxy(req, res);
    return;
  }
  if (req.method !== 'GET' && req.method !== 'HEAD') {
    res.writeHead(405).end();
    return;
  }
  let decoded;
  try {
    decoded = decodeURIComponent(url.pathname);
  } catch {
    res.writeHead(400).end(); // malformed percent-encoding must not throw out of the handler
    return;
  }
  const rel = normalize(decoded).replace(/^([/\\])+/, '');
  const file = resolve(root, rel);
  if (!file.startsWith(root + sep) && file !== root) {
    res.writeHead(400).end();
    return;
  }
  if (rel && existsSync(file) && statSync(file).isFile()) {
    serveFile(res, file);
    return;
  }
  // client-side route: hand back the app shell
  serveFile(res, join(root, 'index.html'));
});

// last resort: record anything unexpected on stderr (the launcher keeps it in web.err.log) and keep serving
process.on('uncaughtException', (err) => process.stderr.write(`${new Date().toISOString()} uncaught: ${err?.stack ?? err}\n`));

server.listen(port, host, () => log(`serving ${root} on http://${host}:${port}, /api -> ${api.origin}`));
