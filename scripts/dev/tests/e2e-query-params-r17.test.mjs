// Run 17 R1 (FX17-3, F1731 root cause): E2E query-parameter static check.
//   node --test scripts/dev/tests/e2e-query-params-r17.test.mjs
// node:test + node:assert, Node built-ins only; reads the tree, writes nothing.
// For every literal API URL in frontend/e2e/*.ts of the form /api/v1/<path>?<params> (string or template literal; ${...} holes are wildcards),
// the matching MapGet route in backend/src/Wrenchwell.Api/Endpoints/*.cs is found (group prefixes from MapGroup chains; route parameters such as
// {id:guid} match any segment) and every literal query parameter name in the URL must be a parameter of that handler (a lambda parameter, a
// parameter of a method-group handler, or a property/parameter of an [AsParameters] record or class). Names compare case-insensitively (the
// minimal API binder does). A URL whose route or handler cannot be resolved statically (no matching MapGet, an unparseable handler, or a handler
// that reads HttpRequest.Query by hand) is listed as unresolved and does not fail by itself; the unresolved count may not grow above the baseline.
// Expected red on eec73dbb: frontend/e2e/support-run9.ts calls /api/v1/assets?q=Press%204 while the assets list binds `search`
// (backend/src/Wrenchwell.Api/Endpoints/AssetEndpoints.cs:20), so the Run 9 precondition silently read an unfiltered first page (F1731).
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync, readdirSync, existsSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const repo = resolve(here, '..', '..', '..');
const e2eDir = join(repo, 'frontend', 'e2e');
const endpointsDir = join(repo, 'backend', 'src', 'Wrenchwell.Api', 'Endpoints');

// Measured on eec73dbb (Run 17 R1, QA red-first): the number of distinct (file, URL) uses that cannot be resolved statically. May go down, never up.
const UNRESOLVED_BASELINE = 1; // run15-walkthrough.spec.ts:541 (/reports/{code}/rows reads from, to and filters from HttpRequest by hand)

const HOLE = '\u0000';

// ---------- TypeScript side: string and template literals (holes replaced by HOLE) ----------

/** Every string/template literal of a TS source with its line, template holes replaced by HOLE (nested literals inside holes are collected too). */
export function tsLiterals(src) {
  const out = [];
  let i = 0;
  const lineAt = (pos) => src.slice(0, pos).split('\n').length;
  function scanCode(stopAtBrace) {
    let depth = 0;
    while (i < src.length) {
      const c = src[i];
      if (c === '/' && src[i + 1] === '/') { while (i < src.length && src[i] !== '\n') i++; continue; }
      if (c === '/' && src[i + 1] === '*') { const e = src.indexOf('*/', i + 2); i = e < 0 ? src.length : e + 2; continue; }
      if (c === '\'' || c === '"') { const start = i; i++; let s = ''; while (i < src.length && src[i] !== c && src[i] !== '\n') { if (src[i] === '\\') { s += src[i + 1]; i += 2; continue; } s += src[i++]; } i++; out.push({ text: s, line: lineAt(start) }); continue; }
      if (c === '`') { const start = i; i++; out.push({ text: scanTemplate(), line: lineAt(start) }); continue; }
      if (stopAtBrace) {
        if (c === '{') depth++;
        else if (c === '}') { if (depth === 0) { i++; return; } depth--; }
      }
      i++;
    }
  }
  function scanTemplate() {
    let s = '';
    while (i < src.length && src[i] !== '`') {
      if (src[i] === '\\') { s += src[i + 1]; i += 2; continue; }
      if (src[i] === '$' && src[i + 1] === '{') { i += 2; scanCode(true); s += HOLE; continue; }
      s += src[i++];
    }
    i++;
    return s;
  }
  scanCode(false);
  return out;
}

/** The /api/v1 GET-style URLs with a query string in one literal: { path, names } (names are the literal parameter names only). */
export function urlsIn(text) {
  const found = [];
  const re = /\/api\/v1\/[^\s'"`]*\?[^\s'"`]*/g;
  let m;
  while ((m = re.exec(text))) {
    const url = m[0];
    const q = url.indexOf('?');
    const path = url.slice('/api/v1'.length, q);
    if (/[()*\\$+[\]|^]/.test(path)) continue; // a regular expression, not a URL
    const names = [];
    for (const part of url.slice(q + 1).split('&')) {
      const name = decodeURIComponent(part.split('=')[0] ?? '');
      if (!name || name.includes(HOLE) || !/^[A-Za-z_][A-Za-z0-9_.]*$/.test(name)) continue; // a dynamic name or a built query
      names.push(name);
    }
    if (names.length) found.push({ path: path.replace(/\/+$/, ''), names, url: url.replace(new RegExp(HOLE, 'g'), '${...}') });
  }
  return found;
}

// ---------- C# side: MapGroup prefixes, MapGet routes and their handler parameters ----------

/** Index just past the C# construct starting at i that ends with the matching closing bracket (strings, chars and comments skipped). */
function matchClose(src, i) {
  const open = src[i];
  const close = { '(': ')', '[': ']', '{': '}' }[open];
  let depth = 0;
  while (i < src.length) {
    const c = src[i];
    if (c === '/' && src[i + 1] === '/') { while (i < src.length && src[i] !== '\n') i++; continue; }
    if (c === '/' && src[i + 1] === '*') { const e = src.indexOf('*/', i + 2); i = e < 0 ? src.length : e + 2; continue; }
    if (c === '"' || (c === '@' && src[i + 1] === '"') || (c === '$' && (src[i + 1] === '"' || src[i + 1] === '@'))) { i = skipCsString(src, i); continue; }
    if (c === '\'') { i++; while (i < src.length && src[i] !== '\'') { if (src[i] === '\\') i++; i++; } i++; continue; }
    if (c === open) depth++;
    else if (c === close) { depth--; if (depth === 0) return i + 1; }
    i++;
  }
  return src.length;
}

function skipCsString(src, i) {
  let interp = false, verbatim = false;
  while (src[i] === '$' || src[i] === '@') { if (src[i] === '$') interp = true; else verbatim = true; i++; }
  if (src.startsWith('"""', i)) { const e = src.indexOf('"""', i + 3); return e < 0 ? src.length : e + 3; }
  i++; // opening quote
  while (i < src.length) {
    const c = src[i];
    if (!verbatim && c === '\\') { i += 2; continue; }
    if (c === '"') { if (verbatim && src[i + 1] === '"') { i += 2; continue; } return i + 1; }
    if (interp && c === '{') { if (src[i + 1] === '{') { i += 2; continue; } i = matchClose(src, i); continue; }
    i++;
  }
  return i;
}

/** Split at top-level commas. */
function splitTop(s) {
  const parts = [];
  let depth = 0, cur = '';
  for (let i = 0; i < s.length; i++) {
    const c = s[i];
    if (c === '"') { const e = skipCsString(s, i); cur += s.slice(i, e); i = e - 1; continue; }
    if ('([{<'.includes(c)) depth++;
    else if (')]}>'.includes(c)) depth--;
    if (c === ',' && depth === 0) { parts.push(cur); cur = ''; continue; }
    cur += c;
  }
  if (cur.trim()) parts.push(cur);
  return parts;
}

/** Parameters of a C# parameter list text: { name, type, asParameters }. */
function parseParams(list) {
  return splitTop(list).map((p) => {
    const asParameters = /\[\s*AsParameters\s*\]/.test(p);
    const clean = p.replace(/\[[^\]]*\]/g, '').replace(/=.*$/s, '').replace(/\bthis\b/, '').trim();
    const m = clean.match(/^(.*?)\s*\b([A-Za-z_]\w*)$/s);
    return m ? { type: m[1].trim(), name: m[2], asParameters } : null;
  }).filter(Boolean);
}

let csCache;
function csSources() {
  if (!csCache) csCache = readdirSync(endpointsDir).filter((f) => f.endsWith('.cs')).map((f) => ({ file: f, src: readFileSync(join(endpointsDir, f), 'utf8') }));
  return csCache;
}

/** Property/parameter names of a record or class named `name` in the endpoint sources (for [AsParameters]). */
function membersOf(typeName) {
  const short = typeName.replace(/\?$/, '').split('.').pop();
  for (const { src } of csSources()) {
    const rec = new RegExp(`\\brecord\\s+(class\\s+|struct\\s+)?${short}\\s*\\(`).exec(src);
    if (rec) { const open = rec.index + rec[0].length - 1; return parseParams(src.slice(open + 1, matchClose(src, open) - 1)).map((p) => p.name); }
    const cls = new RegExp(`\\b(class|struct)\\s+${short}\\b[^{]*\\{`).exec(src);
    if (cls) {
      const open = cls.index + cls[0].length - 1;
      const body = src.slice(open, matchClose(src, open));
      return [...body.matchAll(/public\s+[\w<>?,.\s[\]]+?\s+([A-Za-z_]\w*)\s*\{\s*get;/g)].map((x) => x[1]);
    }
  }
  return null;
}

/** Every MapGet route: { file, line, route, names (lowercased) | null, dynamic (the handler reads the query by hand) }. */
export function routes() {
  const sources = [...csSources(), { file: 'Program.cs', src: readFileSync(join(endpointsDir, '..', 'Program.cs'), 'utf8'), program: true }];
  // methods taking a RouteGroupBuilder first parameter (extension or helper): their prefix comes from the call sites, propagated to a fixpoint
  const methods = new Map();
  for (const { src } of sources) for (const m of src.matchAll(/static\s+void\s+([A-Za-z_]\w*)\s*\(\s*(?:this\s+)?RouteGroupBuilder\s+([A-Za-z_]\w*)/g)) methods.set(m[1], undefined);
  const scan = (collect) => {
    let changed = false;
    const all = [];
    for (const { file, src, program } of sources) {
      const events = [];
      for (const m of src.matchAll(/static\s+void\s+([A-Za-z_]\w*)\s*\(\s*(?:this\s+)?RouteGroupBuilder\s+([A-Za-z_]\w*)/g)) events.push({ at: m.index, kind: 'decl', method: m[1], param: m[2] });
      for (const m of src.matchAll(/\b(?:var|RouteGroupBuilder)\s+([A-Za-z_]\w*)\s*=\s*([A-Za-z_]\w*)\.MapGroup\(\s*"([^"]*)"\s*\)/g)) events.push({ at: m.index, kind: 'group', name: m[1], parent: m[2], prefix: m[3] });
      for (const m of src.matchAll(/\b([A-Za-z_]\w*)((?:\.MapGroup\(\s*"[^"]*"\s*\))*)\.([A-Za-z_]\w*)\(/g)) if (methods.has(m[3])) events.push({ at: m.index, kind: 'call', recv: m[1], extra: [...m[2].matchAll(/"([^"]*)"/g)].map((x) => x[1]).join(''), method: m[3] });
      for (const m of src.matchAll(/\b([A-Za-z_]\w*)\(\s*([A-Za-z_]\w*)((?:\.MapGroup\(\s*"[^"]*"\s*\))*)\s*[,)]/g)) if (methods.has(m[1])) events.push({ at: m.index, kind: 'call', recv: m[2], extra: [...m[3].matchAll(/"([^"]*)"/g)].map((x) => x[1]).join(''), method: m[1] });
      for (const m of src.matchAll(/\b([A-Za-z_]\w*)\.MapGet\(\s*"([^"]*)"\s*,/g)) events.push({ at: m.index, kind: 'get', recv: m[1], path: m[2], argAt: m.index + m[0].length });
      events.sort((a, b) => a.at - b.at);
      let groups = new Map(program ? [['api', '']] : []);
      for (const e of events) {
        if (e.kind === 'decl') { groups = new Map(); const p = methods.get(e.method); if (p !== undefined) groups.set(e.param, p); continue; }
        if (e.kind === 'group') { if (groups.has(e.parent)) groups.set(e.name, groups.get(e.parent) + e.prefix); continue; }
        if (e.kind === 'call') { if (groups.has(e.recv) && methods.get(e.method) === undefined) { methods.set(e.method, groups.get(e.recv) + e.extra); changed = true; } continue; }
        if (collect && !program) all.push(routeOf(file, src, e, groups.has(e.recv) ? groups.get(e.recv) : null));
      }
    }
    return collect ? all : changed;
  };
  for (let k = 0; k < 20 && scan(false); k++);
  return scan(true);
}

function routeOf(file, src, e, base) {
  const line = src.slice(0, e.at).split('\n').length;
  const route = base === null ? null : (base + '/' + e.path).replace(/\/+/g, '/').replace(/\/$/, '') || '/';
  const callOpen = src.indexOf('(', e.at + e.recv.length);
  const callText = src.slice(callOpen, matchClose(src, callOpen));
  let params = null;
  const rest = src.slice(e.argAt).replace(/^\s+/, '');
  const lam = rest.match(/^(?:static\s+)?(?:async\s+)?\(/);
  if (lam) {
    const open = e.argAt + (src.slice(e.argAt).length - rest.length) + lam[0].length - 1;
    params = parseParams(src.slice(open + 1, matchClose(src, open) - 1));
  } else {
    const mg = rest.match(/^([A-Za-z_][\w.]*)\s*\)/);
    if (mg) {
      const method = mg[1].split('.').pop();
      for (const { src: s2 } of csSources()) {
        const def = new RegExp(`static\\s+[^;=(]*?\\b${method}\\s*\\(`).exec(s2);
        if (def) { const open = def.index + def[0].length - 1; params = parseParams(s2.slice(open + 1, matchClose(s2, open) - 1)); break; }
      }
    }
  }
  let names = null;
  if (params) {
    names = new Set();
    for (const p of params) {
      if (p.asParameters) { const mem = membersOf(p.type); if (mem === null) { names = null; break; } mem.forEach((n) => names.add(n.toLowerCase())); }
      else names.add(p.name.toLowerCase());
    }
  }
  // a handler that reads the query by hand (Request.Query in its body, or an HttpRequest/HttpContext it hands to a helper) cannot be checked statically
  const dynamic = /\.Query\b/.test(callText) || !!params?.some((p) => /\bHttp(Request|Context)$/.test(p.type));
  return { file, line, route, names, dynamic };
}

const segs = (p) => p.split('/').filter(Boolean);
function segMatch(urlSeg, routeSeg) {
  if (/^\{.*\}$/.test(routeSeg)) return true;
  if (urlSeg.includes(HOLE)) return new RegExp('^' + urlSeg.split(HOLE).map((x) => x.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')).join('.*') + '$', 'i').test(routeSeg);
  return urlSeg.toLowerCase() === routeSeg.toLowerCase();
}

/** Check one URL against the routes: { status: 'ok' | 'mismatch' | 'unresolved', missing, route }. */
export function check(u, allRoutes) {
  const us = segs(u.path);
  const cands = allRoutes.filter((r) => r.route !== null && segs(r.route).length === us.length && segs(r.route).every((s, k) => segMatch(us[k], s)));
  if (!cands.length) return { status: 'unresolved', reason: 'no MapGet route matches' };
  // the most specific candidates first: literal segments beat route parameters
  const score = (r) => segs(r.route).filter((s) => !s.startsWith('{')).length;
  const best = Math.max(...cands.map(score));
  const top = cands.filter((r) => score(r) === best);
  let lastMissing = null, lastRoute = null, anyDynamic = false;
  for (const r of top) {
    if (!r.names) { anyDynamic = true; continue; }
    const missing = u.names.filter((n) => !r.names.has(n.toLowerCase()));
    if (!missing.length) return { status: 'ok' };
    if (r.dynamic) { anyDynamic = true; continue; }
    lastMissing = missing; lastRoute = r;
  }
  if (lastMissing) return { status: 'mismatch', missing: lastMissing, route: `${lastRoute.route} (${lastRoute.file}:${lastRoute.line})` };
  return { status: 'unresolved', reason: anyDynamic ? 'handler reads the query by hand or is not parseable' : 'no handler' };
}

/** Analyse the whole E2E folder. */
export function analyse() {
  const allRoutes = routes();
  const mismatches = [], unresolved = [];
  let checked = 0;
  for (const f of readdirSync(e2eDir).filter((n) => n.endsWith('.ts')).sort()) {
    const seen = new Set();
    for (const lit of tsLiterals(readFileSync(join(e2eDir, f), 'utf8'))) {
      for (const u of urlsIn(lit.text)) {
        const key = `${f}|${u.url}`;
        const r = check(u, allRoutes);
        checked++;
        if (r.status === 'mismatch') mismatches.push(`${f}:${lit.line} ${u.url} -> query name(s) [${r.missing.join(', ')}] not bound by GET /api/v1${r.route}`);
        else if (r.status === 'unresolved' && !seen.has(key)) { seen.add(key); unresolved.push(`${f}:${lit.line} ${u.url} (${r.reason})`); }
      }
    }
  }
  return { checked, mismatches, unresolved, routeCount: allRoutes.length };
}

test('FX17-3: the analyser finds the E2E folder and the endpoint sources (fixture control)', () => {
  assert.ok(existsSync(e2eDir) && existsSync(endpointsDir), 'frontend/e2e and the API Endpoints folder exist');
  const r = routes();
  assert.ok(r.length > 300, `at least 300 MapGet routes parsed, got ${r.length}`);
  const list = r.find((x) => x.route === '/assets' && x.file === 'AssetEndpoints.cs');
  assert.ok(list && list.names && list.names.has('search') && !list.names.has('q'), 'the assets list route binds search and not q');
  const wo = r.find((x) => x.route === '/work-orders' && x.names);
  if (wo) assert.ok(wo.names.has('q') && wo.names.has('pagesize'), 'the [AsParameters] class members of the work-order list are bound');
});

test('FX17-3 (positive control): a synthetic q= on the assets list is a mismatch, search= is accepted, a wildcard path segment resolves', () => {
  const all = routes();
  const [bad] = urlsIn('/api/v1/assets?q=Press%204');
  assert.equal(check(bad, all).status, 'mismatch', 'q= on /assets is flagged');
  const [good] = urlsIn(`/api/v1/assets?search=${HOLE}&page=1&pageSize=25`);
  assert.equal(check(good, all).status, 'ok', 'search, page, pageSize on /assets are bound');
  const [lit] = tsLiterals('const u = `/api/v1/assets?nosuch=${encodeURIComponent(x)}&search=${y}`;').map((l) => urlsIn(l.text)).flat();
  assert.deepEqual(lit.names, ['nosuch', 'search'], 'template holes are wildcards and literal names are kept');
  assert.equal(check(lit, all).status, 'mismatch', 'an unknown name inside a template literal is flagged');
});

test('FX17-3: every literal query parameter name in frontend/e2e/*.ts is bound by the matching GET handler', () => {
  const { checked, mismatches } = analyse();
  assert.ok(checked > 50, `at least 50 E2E URLs with query strings checked, got ${checked}`);
  assert.deepEqual(mismatches, [], `E2E URLs send query parameters their GET handler does not bind (silently ignored by the API):\n  ${mismatches.join('\n  ')}`);
});

test('FX17-3: the statically unresolved E2E URL count does not grow above the measured baseline', () => {
  const { unresolved } = analyse();
  assert.ok(unresolved.length <= UNRESOLVED_BASELINE,
    `unresolved E2E URLs grew to ${unresolved.length} (baseline ${UNRESOLVED_BASELINE}); resolve the new one(s) or justify:\n  ${unresolved.join('\n  ')}`);
});

if (process.env['WW_QA_LIST'] === '1') {
  const r = analyse();
  process.stdout.write(`checked ${r.checked}, routes ${r.routeCount}\nMISMATCHES (${r.mismatches.length}):\n  ${r.mismatches.join('\n  ')}\nUNRESOLVED (${r.unresolved.length}):\n  ${r.unresolved.join('\n  ')}\n`);
}
