// Run 17 R1 (FX17-2, F1901): the stored signed-in state per role never survives in a results folder and is never committable.
//   node --test scripts/dev/tests/scrub-e2e-results-r17.test.mjs
// node:test + node:assert, Node built-ins only; same fixture discipline as scrub-e2e-results-cse16.test.mjs (synthetic values, every folder under
// os.tmpdir() removed after each test). This file adds cases; it does not edit the FX16-6, OR16 or CSE16 harnesses.
// F1901: the one-time-code wait is removed by Playwright storage-state files (storage_<role>.json, a `cookies` array holding the session cookie)
// kept in the E2E state folder outside the repo. A storage file copied into a results folder (an attachment, a reporter copy, a person's copy) is a
// live session for whoever reads the folder.
// CONTRACT: after `node scripts/dev/scrub-e2e-results.mjs <folder>` no storage_*.json holding a cookies array remains under the folder unless the
// run exits 1 and names it (refuse, never silent exit 0 with a live session on disk); an ordinary JSON report is kept. The repo .gitignore matches
// storage_*.json and totp_*.txt anywhere under frontend/ (git check-ignore), so a stray copy cannot be committed.
// Expected red on eec73dbb: the scrubber exits 0 and keeps the storage files; frontend/ ignores neither name.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { existsSync, mkdtempSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, relative, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const repo = resolve(here, '..', '..', '..');
const script = process.env['WW_QA_SCRUB_TARGET'] || resolve(here, '..', 'scrub-e2e-results.mjs');

// synthetic values only (never real credentials or real session cookies)
const DEV = 'QaR17.dev+Val$(x)4Hm';
const OPERATOR = 'QaR17.op+Val$(y)8Pw';
const COOKIE = 'QaR17-synthetic-session-cookie-value-0001';

const storageState = (cookie) => JSON.stringify({
  cookies: [{ name: 'ww_session', value: cookie, domain: '127.0.0.1', path: '/', expires: -1, httpOnly: true, secure: false, sameSite: 'Strict' }],
  origins: [{ origin: 'http://127.0.0.1:4400', localStorage: [] }],
});

function fixture() {
  const root = mkdtempSync(join(tmpdir(), 'ww-scrub-r17-'));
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

/** Outcome rule: every storage file is gone, or the run exits 1 and names each one still present; the output never carries the cookie value. */
function assertStorageHandled(f, r, files) {
  assert.notEqual(r.code, null, 'the scrubber did not exit (timeout or signal)');
  assert.ok(!r.out.includes(COOKIE), 'the scrubber output contains the session cookie value');
  const left = files.filter((p) => existsSync(p));
  if (r.code === 0) {
    assert.deepEqual(left.map((p) => relative(f.results, p)), [], 'exit 0 while a Playwright storage-state file (a live session) remains in the results folder');
  } else {
    assert.equal(r.code, 1, `a refused storage file is exit 1 (2 is a usage or configuration error), got ${r.code}: ${r.out}`);
    assert.ok(left.length > 0, 'exit 1 is a refusal only when a storage file remains');
    for (const p of left) {
      const rel = relative(f.results, p);
      assert.ok([rel, rel.replace(/\\/g, '/'), p, p.replace(/\\/g, '/')].some((s) => r.out.includes(s)), `the output names the remaining storage file ${rel}`);
    }
  }
}

test('FX17-2: a storage_<role>.json with a cookies array at the top of a results folder is removed or refused', () => {
  const f = fixture();
  try {
    const p = join(f.results, 'storage_admin.json');
    writeFileSync(p, storageState(COOKIE));
    assertStorageHandled(f, run(f.results, f), [p]);
  } finally { f.cleanup(); }
});

test('FX17-2: storage files nested in a test attachment folder (two roles) are removed or refused', () => {
  const f = fixture();
  try {
    const sub = join(f.results, 'run12-r1-lockout-chromium', 'attachments');
    mkdirSync(sub, { recursive: true });
    const a = join(sub, 'storage_technician.json');
    const b = join(f.results, 'run12-r1-lockout-chromium', 'storage_supervisor.json');
    writeFileSync(a, storageState(COOKIE));
    writeFileSync(b, storageState(COOKIE));
    assertStorageHandled(f, run(f.results, f), [a, b]);
  } finally { f.cleanup(); }
});

test('FX17-2 (control): an ordinary JSON report (no storage_ name) is kept unchanged and a clean folder exits 0', () => {
  const f = fixture();
  try {
    const p = join(f.results, 'results.json');
    const body = JSON.stringify({ suites: [], stats: { expected: 3 }, note: 'synthetic QA fixture, cookies: none' });
    writeFileSync(p, body);
    const r = run(f.results, f);
    assert.equal(r.code, 0, `a clean folder exits 0, got ${r.code}: ${r.out}`);
    assert.equal(readFileSync(p, 'utf8'), body, 'the report is unchanged');
  } finally { f.cleanup(); }
});

test('FX17-2: the repo .gitignore matches storage_*.json and totp_*.txt anywhere under frontend/ (git check-ignore)', () => {
  const paths = [
    'frontend/storage_admin.json',
    'frontend/e2e/storage_technician.json',
    'frontend/e2e/.state/storage_supervisor.json',
    'frontend/test-results/run12-r1/storage_admin.json',
    'frontend/totp_admin.txt',
    'frontend/e2e/totp_technician.txt',
    'frontend/e2e/.state/totp_supervisor.txt',
  ];
  const notIgnored = [];
  for (const p of paths) {
    const r = spawnSync('git', ['check-ignore', '-q', '--no-index', p], { cwd: repo, encoding: 'utf8' });
    assert.notEqual(r.status, 128, `git check-ignore failed: ${r.stderr}`);
    if (r.status !== 0) notIgnored.push(p);
  }
  assert.deepEqual(notIgnored, [], `paths a stray storage-state or TOTP key copy could be committed from: ${notIgnored.join(', ')}`);
});

test('FX17-2 (control): an ordinary E2E spec and an ordinary JSON fixture under frontend/ are not ignored', () => {
  for (const p of ['frontend/e2e/support-run9.ts', 'frontend/package.json']) {
    const r = spawnSync('git', ['check-ignore', '-q', '--no-index', p], { cwd: repo, encoding: 'utf8' });
    assert.equal(r.status, 1, `${p} must not be ignored (status ${r.status})`);
  }
});
