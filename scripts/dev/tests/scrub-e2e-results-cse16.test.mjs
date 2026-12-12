// Harness for CSE16-4 (Run 16 Gate 4 Compliance/Security; scripts/dev/scrub-e2e-results.mjs:52-56 at db32fb75).
//   node --test scripts/dev/tests/scrub-e2e-results-cse16.test.mjs
// node:test + node:assert, Node built-ins only; same fixture discipline as scrub-e2e-results-or16.test.mjs (synthetic secrets, every folder under
// os.tmpdir() removed after each test). This file adds cases; it does not edit the FX16-6 or OR16 harnesses.
// Finding: the residue scan looks for each value in UTF-8, UTF-16LE and URL-encoded form only; a value present only as standard base64 of its
// UTF-8 bytes (a recorded Authorization header, a data: URL, a JSON blob, a video container string) survives with exit 0.
// CONTRACT (the OR16 flag-and-fail behaviour extended): a value present only in base64 form in a .json or a .webm ends the run with exit 1 naming
// the file (never the value), or is redacted in a text file. The assertion is outcome-based as in OR16: AFTER the run, either the exit code is 1
// and the output names every residual file, or no file under the folder still holds the value in base64 (or any other) form. Exit 0 with the
// base64 value still on disk is the failure.
// Expected red at db32fb75: every case below exits 0 with the base64 value still in the file.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { existsSync, mkdtempSync, mkdirSync, readFileSync, readdirSync, rmSync, statSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, relative, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const script = process.env['WW_QA_SCRUB_TARGET'] || resolve(here, '..', 'scrub-e2e-results.mjs');

// synthetic test values only (never real credentials); lengths 22 and 23, so the two base64 forms end in "==" and "=" padding
const DEV = 'QaCse16.dev+Val$(x)9Kq';
const OPERATOR = 'QaCse16.op+Val$(y)7Zt12';

const b64 = (v) => Buffer.from(v, 'utf8').toString('base64');

/** Every byte form a value may take in an artifact (the OR16 forms plus standard base64 of the UTF-8 bytes). */
function forms(v) {
  const enc = encodeURIComponent(v);
  return [
    ['utf8', Buffer.from(v, 'utf8')],
    ['utf16le', Buffer.from(v, 'utf16le')],
    ['url', Buffer.from(enc, 'utf8')],
    ['url-lower', Buffer.from(enc.replace(/%[0-9A-F]{2}/g, (m) => m.toLowerCase()), 'utf8')],
    ['base64', Buffer.from(b64(v), 'utf8')],
  ];
}

function fixture() {
  const root = mkdtempSync(join(tmpdir(), 'ww-scrub-cse16-'));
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

/** The outcome rule: exit 0 only when nothing remains; exit 1 names every residual file; the output never carries a value form. */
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

test('CSE16-4: a value present only as standard base64 in a .json (a recorded request body) is redacted, deleted or flagged (never exit 0 with it on disk)', () => {
  const f = fixture();
  try {
    const p = join(f.results, 'request-body.json');
    writeFileSync(p, JSON.stringify({ url: '/api/v1/auth/sign-in', postDataBase64: b64(DEV), note: 'synthetic QA fixture' }));
    // fixture control: no plain, UTF-16LE or URL-encoded form is present (base64 only)
    assert.deepEqual(residue(f.results).filter((h) => !h.endsWith('(base64)')), [], 'fixture: only the base64 form is present');
    assertHandled(f, run(f.results, f));
  } finally { f.cleanup(); }
});

test('CSE16-4: a value present only as standard base64 inside a non-listed binary artifact (.webm-like) is deleted or flagged', () => {
  const f = fixture();
  try {
    const sub = join(f.results, 'run16-walkthrough-desktop-sign-in');
    mkdirSync(sub);
    const p = join(sub, 'video.webm');
    writeFileSync(p, Buffer.concat([Buffer.from([0x1a, 0x45, 0xdf, 0xa3, 0x00]), Buffer.from(b64(OPERATOR), 'utf8'), Buffer.from([0x00, 0x00, 0x7f])]));
    assert.deepEqual(residue(f.results).filter((h) => !h.endsWith('(base64)')), [], 'fixture: only the base64 form is present');
    assertHandled(f, run(f.results, f));
  } finally { f.cleanup(); }
});

test('CSE16-4 (control, pin): a results folder with neither value in any form (base64 included) exits 0 and keeps the file', () => {
  const f = fixture();
  try {
    const p = join(f.results, 'clean.json');
    const clean = JSON.stringify({ postDataBase64: b64('QaCse16.not-a-password'), ok: true });
    writeFileSync(p, clean);
    const r = run(f.results, f);
    assert.equal(r.code, 0, `a clean folder exits 0, got ${r.code}: ${r.out}`);
    assert.equal(readFileSync(p, 'utf8'), clean, 'the clean file is unchanged');
  } finally { f.cleanup(); }
});
