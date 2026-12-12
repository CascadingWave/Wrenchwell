// Harness for OR16 (Run 16 review R3 at 6286f9e3; scripts/dev/scrub-e2e-results.mjs:52 at a8e11da8).
//   node --test scripts/dev/tests/scrub-e2e-results-or16.test.mjs
// node:test + node:assert, Node built-ins only; same fixture discipline as scrub-e2e-results.test.mjs (synthetic secrets with regex
// metacharacters, every folder under os.tmpdir() removed after each test). This file adds cases; it does not edit the FX16-6 harness.
// Review finding: the scrubber rewrites only .md .txt .json .log .html .yml read as UTF-8 and re-scans every file for the UTF-8 bytes of a value
// only, so a value written as UTF-16LE (a Windows tool, a trace or video container string table) or URL-encoded (a request URL, a HAR, a form
// body in a log) survives with exit 0. Disposition (secret handling, conservative): every non-allowlisted file is scanned as bytes in UTF-8,
// UTF-16LE and URL-encoded forms; a value found is redacted, or the file is deleted, or the run exits 1 naming the file (never the value).
// The assertion is outcome-based so any of those three remedies passes: AFTER the run, either the exit code is non-zero and the output names
// the file, or no file under the folder still holds the value in any of the forms. Exit 0 with the value still on disk is the failure.
// Expected red on a8e11da8: every case below exits 0 with the encoded value still in the file.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { existsSync, mkdtempSync, mkdirSync, readFileSync, readdirSync, rmSync, statSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, relative, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const script = process.env['WW_QA_SCRUB_TARGET'] || resolve(here, '..', 'scrub-e2e-results.mjs');

// synthetic test values only (never real credentials); + and $ change under URL encoding
const DEV = 'QaOr16.dev+Val$(x)9Kq';
const OPERATOR = 'QaOr16.op+Val$(y)7Zt';

/** Every byte form a value may take in an artifact (the forms the scrubber must recognise). */
function forms(v) {
  const enc = encodeURIComponent(v);
  return [
    ['utf8', Buffer.from(v, 'utf8')],
    ['utf16le', Buffer.from(v, 'utf16le')],
    ['url', Buffer.from(enc, 'utf8')],
    ['url-lower', Buffer.from(enc.replace(/%[0-9A-F]{2}/g, (m) => m.toLowerCase()), 'utf8')],
  ];
}

function fixture() {
  const root = mkdtempSync(join(tmpdir(), 'ww-scrub-or16-'));
  const secrets = join(root, 'secrets');
  const results = join(root, 'results');
  mkdirSync(secrets);
  mkdirSync(results);
  const devFile = join(secrets, 'dev_users.pw');
  const opFile = join(secrets, 'operator.pw');
  writeFileSync(devFile, `${DEV}\n`);
  writeFileSync(opFile, `${OPERATOR}\n`);
  return { root, results, devFile, opFile, cleanup: () => rmSync(root, { recursive: true, force: true }) };
}

function run(resultsDir, f) {
  assert.ok(existsSync(script), `scripts/dev/scrub-e2e-results.mjs is absent (${script})`);
  const base = { ...process.env };
  for (const k of ['WW_E2E_PASSWORD_FILE', 'WW_E2E_OPERATOR_PASSWORD_FILE', 'WW_MOBILE_E2E_PASSWORD', 'WW_E2E_TRACE']) delete base[k];
  const r = spawnSync(process.execPath, [script, resultsDir], {
    env: { ...base, WW_E2E_PASSWORD_FILE: f.devFile, WW_E2E_OPERATOR_PASSWORD_FILE: f.opFile }, encoding: 'utf8', timeout: 60_000,
  });
  return { code: r.status, out: `${r.stdout ?? ''}\n${r.stderr ?? ''}` };
}

function walk(dir) {
  const acc = [];
  for (const n of readdirSync(dir)) {
    const p = join(dir, n);
    if (statSync(p).isDirectory()) acc.push(...walk(p)); else acc.push(p);
  }
  return acc;
}

/** The files (relative) still holding any value in any form, with the form name. */
function residue(results) {
  const hits = [];
  for (const file of walk(results)) {
    const bytes = readFileSync(file);
    for (const v of [DEV, OPERATOR]) for (const [name, b] of forms(v)) if (bytes.includes(b)) hits.push(`${relative(results, file)} (${name})`);
  }
  return hits;
}

/** The outcome rule: exit 0 only when nothing remains; a non-zero exit names every residual file; the output never carries a value form. */
function assertHandled(f, r) {
  for (const v of [DEV, OPERATOR]) for (const [name, b] of forms(v)) assert.ok(!r.out.includes(b.toString('utf8')), `the scrubber output contains a password value (${name})`);
  assert.notEqual(r.code, null, 'the scrubber did not exit (timeout or signal)');
  const left = residue(f.results);
  if (r.code === 0) {
    assert.deepEqual(left, [], `exit 0 while a password value remains on disk: ${left.join(', ')}`);
  } else {
    assert.equal(r.code, 1, `a remaining value is exit 1 (2 is a usage or configuration error), got ${r.code}`);
    for (const hit of left) {
      const rel = hit.replace(/ \(.*\)$/, '');
      const named = [rel, rel.replace(/\\/g, '/'), join(f.results, rel), join(f.results, rel).replace(/\\/g, '/')].some((s) => r.out.includes(s));
      assert.ok(named, `the output names the residual file ${rel}`);
    }
  }
}

test('OR16: a value written as UTF-16LE in a listed text type (.txt with a BOM) is redacted, deleted or flagged (never exit 0 with it on disk)', () => {
  const f = fixture();
  try {
    const p = join(f.results, 'console-utf16.txt');
    writeFileSync(p, Buffer.concat([Buffer.from([0xff, 0xfe]), Buffer.from(`Password: ${DEV}\r\noperator ${OPERATOR}\r\n`, 'utf16le')]));
    assertHandled(f, run(f.results, f));
  } finally { f.cleanup(); }
});

test('OR16: a value written as UTF-16LE inside a non-listed binary artifact (.webm-like) is deleted or flagged', () => {
  const f = fixture();
  try {
    const sub = join(f.results, 'run15-walkthrough-desktop-sign-in');
    mkdirSync(sub);
    const p = join(sub, 'video.webm');
    writeFileSync(p, Buffer.concat([Buffer.from([0x1a, 0x45, 0xdf, 0xa3, 0x00]), Buffer.from(DEV, 'utf16le'), Buffer.from([0x00, 0x00, 0x7f])]));
    assertHandled(f, run(f.results, f));
  } finally { f.cleanup(); }
});

test('OR16: a URL-encoded value in a listed .log and in a non-listed .har is redacted, deleted or flagged', () => {
  const f = fixture();
  try {
    const log = join(f.results, 'network.log');
    const har = join(f.results, 'session.har');
    writeFileSync(log, `POST /api/v1/auth/sign-in body=email%3Dtech%40acme.test%26password%3D${encodeURIComponent(DEV)}\n`);
    writeFileSync(har, JSON.stringify({ log: { entries: [{ request: { url: `https://127.0.0.1/cb?pw=${encodeURIComponent(OPERATOR)}` } }] } }));
    assertHandled(f, run(f.results, f));
  } finally { f.cleanup(); }
});

test('OR16: a URL-encoded value with lower-case escapes (%2b %24) in a listed .md is redacted, deleted or flagged', () => {
  const f = fixture();
  try {
    const p = join(f.results, 'error-context.md');
    const lower = encodeURIComponent(DEV).replace(/%[0-9A-F]{2}/g, (m) => m.toLowerCase());
    writeFileSync(p, `- link "Retry" [ref=e9]: /sign-in?password=${lower}\n`);
    assertHandled(f, run(f.results, f));
  } finally { f.cleanup(); }
});
