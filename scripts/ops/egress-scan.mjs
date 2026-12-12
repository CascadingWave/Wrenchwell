#!/usr/bin/env node
// Wrenchwell packaged-artifact egress scan (PLT-04 AC3, decision D74). Node built-ins only.
// Scans what ships (publish output folders, the production web build, an exported image filesystem) for hard-coded
// absolute addresses, and lints the packaging files (Dockerfiles, compose, Caddyfile) for anything that would make
// the installed product call out. The allow-list is the one of the structural NoEgress test plus reviewed entries in
// scripts/ops/egress-allowlist.txt. Run through scripts/ops/egress-scan.sh or egress-scan.ps1; --help for usage.
import { readFileSync, readdirSync, statSync, existsSync, appendFileSync, mkdirSync } from 'node:fs';
import { join, basename, dirname, extname, relative, resolve } from 'node:path';
import { createHash } from 'node:crypto';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const repo = resolve(here, '..', '..');
const usage = `Usage: scripts/ops/egress-scan.(sh|ps1) --log <file> [--path <folder or file>]... [--packaging <repo folder>] [--allowlist <file>] [--exclude <regex>]

Scans every file under each --path (publish output of the API, Worker and Tools, frontend/dist, or a folder holding
an exported image filesystem: docker export <container> | tar -x -C <folder>). Text files are read as UTF-8; binary
files (.dll, .exe, .so ...) are read for ASCII/UTF-8 and UTF-16 strings, so string literals inside assemblies are seen.
Every absolute http(s)/ws(s)/ftp address found is checked against the allow-list:
  - loopback, XML/SVG/MathML namespaces (www.w3.org), json-schema.org, Angular's error-reference links, Angular's
    http://fake URL-parser base, RFC 2606 reserved names (example.com/.org/.net, *.test): as in the structural test
    backend/tests/Wrenchwell.Tests.Structural/NoEgressAndNoLicenceTests.cs
  - reviewed entries of the allow-list file (default scripts/ops/egress-allowlist.txt): identifiers, licence and
    documentation strings inside third-party libraries that are never requested; a "third-party:" entry applies only
    to files that are not Wrenchwell's own (Wrenchwell.*.dll, the web build, the packaging files)
Then lints the packaging files under --packaging (default: this repository): compose images come only from the
release tarball (pull_policy never, image names from WW_IMAGE_PREFIX / WW_POSTGRES_IMAGE), the backend network is
internal, no dns: entries; the Caddyfile has admin off, local_certs, ocsp_stapling off and no ACME settings; the
Dockerfiles pin their base images by tag (never latest). With a web build in --path, the sha256 of each inline script
in index.html is printed and must appear in the Caddyfile's Content-Security-Policy.
--exclude skips files whose path matches the regular expression; use it only for files that do not ship (for example
"\.pdb$|\.exe$" when scanning a development build: the images are published without symbols or app host).
Exit code 0 when nothing is flagged, 1 when anything is (each finding is listed), 2 on a usage error.`;

const args = process.argv.slice(2);
const paths = [];
let log = '', allowFile = join(here, 'egress-allowlist.txt'), packaging = repo, exclude = null;
for (let i = 0; i < args.length; i++) {
  const a = args[i];
  if (a === '--help' || a === '-h' || a === '-Help') { console.log(usage); process.exit(0); }
  else if (a === '--path') paths.push(args[++i]);
  else if (a === '--log') log = args[++i];
  else if (a === '--allowlist') allowFile = args[++i];
  else if (a === '--packaging') packaging = args[++i];
  else if (a === '--exclude') exclude = new RegExp(args[++i], 'i');
  else { console.error(`Unknown option ${a} (see --help)`); process.exit(2); }
}
if (!log) { console.error('--log is required (see --help)'); process.exit(2); }
mkdirSync(dirname(resolve(log)), { recursive: true });
const out = (line) => { const t = `${new Date().toISOString().replace(/\.\d+Z$/, 'Z')} [egress-scan] ${line}`; console.log(t); appendFileSync(log, t + '\n'); };

// ---------------------------------------------------------------- allow-list
const builtIn = [
  /^(https?|wss?):\/\/(localhost|127\.0\.0\.1|\[::1\])([:/]|$)/i,
  /^https?:\/\/www\.w3\.org\//i,
  /^https?:\/\/json-schema\.org\//i,
  /^https?:\/\/angular\.dev\/(errors|best-practices|guide|api|tools|reference)/i,
  /^https?:\/\/g\.co\/ng\//i,
  /^http:\/\/fake$/,
  /^https?:\/\/([a-z0-9-]+\.)*(example\.(com|org|net)|[a-z0-9-]+\.test)([:/]|$)/i,
];
const reviewed = [];
if (existsSync(allowFile)) {
  for (const raw of readFileSync(allowFile, 'utf8').split(/\r?\n/)) {
    const line = raw.trim();
    if (!line || line.startsWith('#')) continue;
    const [pat, ...why] = line.split(/\s+#\s+/);
    const thirdPartyOnly = pat.startsWith('third-party:');
    reviewed.push({ re: new RegExp(thirdPartyOnly ? pat.slice('third-party:'.length) : pat, 'i'), thirdPartyOnly, why: why.join(' # '), used: 0 });
  }
} else {
  out(`WARN allow-list ${allowFile} not found: only the built-in entries apply`);
}

// ---------------------------------------------------------------- scanning
const urlRe = /\b(?:https?|wss?|ftp):\/\/[A-Za-z0-9._~:/?#@!$&*+,;=%\[\]-]+/g;
const textExt = new Set(['.js', '.mjs', '.cjs', '.css', '.html', '.htm', '.json', '.map', '.txt', '.xml', '.config', '.yaml', '.yml', '.md', '.sh', '.ps1', '.svg', '.webmanifest', '.conf', '.csv', '.pem', '.crt', '']);
const skipDirs = new Set(['.git', 'node_modules']);
const own = (file) => /(^|[\\/])Wrenchwell\.[^\\/]*\.(dll|exe|pdb|json)$/i.test(file) || /[\\/](browser|dist)[\\/]/i.test(file) && !/[\\/]node_modules[\\/]/i.test(file);
const clean = (u) => u.replace(/[.,;:!?*)\]]+$/, '');

function* walk(p) {
  const st = statSync(p);
  if (st.isFile()) { yield p; return; }
  for (const name of readdirSync(p)) {
    if (skipDirs.has(name)) continue;
    const full = join(p, name);
    let s; try { s = statSync(full); } catch { continue; }
    if (s.isDirectory()) yield* walk(full); else if (s.isFile()) yield full;
  }
}

function urlsIn(file) {
  const buf = readFileSync(file);
  const texts = [];
  if (textExt.has(extname(file).toLowerCase()) && !buf.subarray(0, 4096).includes(0)) texts.push(buf.toString('utf8'));
  else {
    texts.push(buf.toString('latin1'));
    texts.push(buf.toString('utf16le'));
    if (buf.length > 1) texts.push(buf.subarray(1).toString('utf16le'));
  }
  const found = new Set();
  for (const t of texts) for (const m of t.matchAll(urlRe)) found.add(clean(m[0]));
  return found;
}

let scanned = 0, flagged = 0, allowedCount = 0;
const findings = [];
const inlineScripts = [];
for (const p of paths) {
  if (!p || !existsSync(p)) { out(`FAIL path ${p} does not exist`); flagged++; continue; }
  for (const file of walk(p)) {
    if (exclude && exclude.test(file)) continue;
    scanned++;
    if (basename(file).toLowerCase() === 'index.html') {
      const html = readFileSync(file, 'utf8');
      for (const m of html.matchAll(/<script(?![^>]*\bsrc=)[^>]*>([\s\S]*?)<\/script>/gi)) {
        if (m[1].trim()) inlineScripts.push({ file, hash: 'sha256-' + createHash('sha256').update(m[1], 'utf8').digest('base64') });
      }
    }
    const isOwn = own(file);
    for (const u of urlsIn(file)) {
      if (builtIn.some((r) => r.test(u))) { allowedCount++; continue; }
      const r = reviewed.find((e) => e.re.test(u) && (!e.thirdPartyOnly || !isOwn));
      if (r) { r.used++; allowedCount++; continue; }
      findings.push({ file: relative(process.cwd(), file), url: u, own: isOwn });
    }
  }
}
for (const f of findings) out(`FAIL ${f.own ? 'own' : 'third-party'} file ${f.file}: ${f.url}`);
flagged += findings.length;
out(`artifacts: ${scanned} file(s) scanned, ${allowedCount} allow-listed address occurrence(s), ${findings.length} not allowed`);
for (const r of reviewed) if (r.used > 0) out(`allowed by review (${r.used}x): ${r.re.source}${r.thirdPartyOnly ? ' [third-party only]' : ''} # ${r.why}`);

// ---------------------------------------------------------------- packaging lint
const lint = (ok, msg) => { if (ok) out(`OK   ${msg}`); else { out(`FAIL ${msg}`); flagged++; } };
const read = (rel) => { const f = join(packaging, rel); return existsSync(f) ? readFileSync(f, 'utf8') : null; };
const compose = read('deploy/compose.yaml');
if (compose) {
  const block = (compose.split(/^services:\s*$/m)[1] || '').split(/^[a-z]/m)[0];
  const services = [...block.matchAll(/^  ([a-z][a-z0-9_-]*):\s*$/gm)].map((m) => m[1]);
  const images = [...compose.matchAll(/^\s+image:\s*(\S+)/gm)].map((m) => m[1]);
  lint(images.length > 0 && images.every((i) => /^\$\{WW_(IMAGE_PREFIX|POSTGRES_IMAGE)/.test(i)), `compose images come from the release tarball names only: ${images.join(', ')}`);
  lint((compose.match(/^\s+pull_policy:\s*never\s*$/gm) || []).length === images.length, `compose: pull_policy never on all ${images.length} services (nothing is pulled at start)`);
  lint(!/^\s+dns:/m.test(compose), 'compose: no dns: servers configured');
  lint(/backend:\s*\n\s+internal:\s*true/.test(compose), 'compose: backend network is internal (no route out)');
  lint(!/https?:\/\/(?!\$\{|127\.0\.0\.1[:/]|localhost[:/])/.test(compose.replace(/^\s*#.*$/gm, '')), 'compose: no hard-coded http(s) address outside comments (loopback health checks only)');
  lint(services.length >= 5, `compose services: ${services.join(', ')}`);
} else { out('FAIL deploy/compose.yaml not found'); flagged++; }
const caddy = read('deploy/Caddyfile');
if (caddy) {
  const body = caddy.replace(/^\s*#.*$/gm, '');
  lint(/^\s*admin off\s*$/m.test(body), 'Caddyfile: admin API off');
  lint(/^\s*local_certs\s*$/m.test(body), 'Caddyfile: local_certs (no ACME issuer is ever used)');
  lint(/^\s*ocsp_stapling off\s*$/m.test(body), 'Caddyfile: ocsp_stapling off (no OCSP responder is contacted)');
  lint(!/\b(acme_ca|acme_dns|acme_eab|email|on_demand|cert_issuer)\b/.test(body), 'Caddyfile: no ACME, e-mail or on-demand certificate settings');
  lint(!/https?:\/\/(?!\{\$)[a-z0-9]/i.test(body), 'Caddyfile: no hard-coded external address');
  const csp = (body.match(/Content-Security-Policy\s+"([^"]+)"/) || [])[1] || '';
  lint(/default-src 'self'/.test(csp) && !/https?:/.test(csp), "Caddyfile: Content-Security-Policy is self-only (default-src 'self', no remote origin)");
  for (const s of inlineScripts) lint(csp.includes(`'${s.hash}'`), `inline script in ${relative(process.cwd(), s.file)} (${s.hash}) is allowed by the Caddyfile CSP`);
} else { out('FAIL deploy/Caddyfile not found'); flagged++; }
for (const df of ['docker/api.Dockerfile', 'docker/worker.Dockerfile', 'docker/web.Dockerfile']) {
  const d = read(df);
  if (!d) { out(`FAIL ${df} not found`); flagged++; continue; }
  const bases = [...d.matchAll(/^ARG\s+\w+_IMAGE=(\S+)/gm)].map((m) => m[1]);
  lint(bases.length > 0 && bases.every((b) => /:[0-9][^:]*$/.test(b) && !/:latest$/.test(b)), `${df}: base images pinned by version tag: ${bases.join(', ')} (build-time registries, never contacted by the installed product)`);
  lint(/^USER\s+\S+/m.test(d), `${df}: runs as a non-root user`);
}
out(flagged === 0 ? 'EGRESS SCAN PASSED' : `EGRESS SCAN FAILED: ${flagged} finding(s)`);
process.exit(flagged === 0 ? 0 : 1);
