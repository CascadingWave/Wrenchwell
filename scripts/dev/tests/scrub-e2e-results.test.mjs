// Harness for FX16-6 (Run 16 R3): scripts/dev/scrub-e2e-results.mjs <resultsDir>.
//   node --test scripts/dev/tests/scrub-e2e-results.test.mjs
// node:test + node:assert, Node built-ins only. No browser, no database: every results folder and password file is a
// synthetic fixture under os.tmpdir() (mkdtemp), removed after each test. The synthetic secrets carry regex metacharacters
// (. + $ ( ) so a scrubber that builds an unescaped RegExp from the value fails here.
// Secrets the scrubber reads (as the E2E suites source them):
//   WW_E2E_PASSWORD_FILE           file holding the dev users' password   (frontend/e2e/support.ts:12, trimmed)
//   WW_E2E_OPERATOR_PASSWORD_FILE  file holding the operator password      (frontend/e2e/support.ts:164, trimmed)
//   WW_MOBILE_E2E_PASSWORD         optional VALUE (not a file) the mobile suite types (e2e-mobile/support.ts:30,
//                                  e2e-mobile/support-w1.ts:24); when set and non-empty it is redacted too; unset is fine
// Both *_FILE variables are required: an unset variable or an unreadable file fails closed (non-zero, nothing printed of
// any value). The spec (FX16-6 Design) does not state this case; fail closed is the harness's choice.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { existsSync, mkdtempSync, mkdirSync, readFileSync, readdirSync, rmSync, statSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, relative, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
// WW_QA_SCRUB_TARGET: harness self-check only (run the cases against another implementation); default is the repo script
const script = process.env['WW_QA_SCRUB_TARGET'] || resolve(here, '..', 'scrub-e2e-results.mjs');

// synthetic test values only (never real credentials)
const DEV = 'QaR3.dev+Val$(x)9Kq';
const OPERATOR = 'QaR3.op+Val$(y)7Zt';
const MOBILE = 'QaR3.mob+Val$(z)4Wp';

function fixture() {
  const root = mkdtempSync(join(tmpdir(), 'ww-scrub-qa-'));
  const secrets = join(root, 'secrets');
  const results = join(root, 'results');
  mkdirSync(secrets);
  mkdirSync(results);
  const devFile = join(secrets, 'dev_users.pw');
  const opFile = join(secrets, 'operator.pw');
  writeFileSync(devFile, `${DEV}\r\n`);          // the readers trim, so must the scrubber
  writeFileSync(opFile, `${OPERATOR}\n`);
  return { root, results, devFile, opFile, cleanup: () => rmSync(root, { recursive: true, force: true }) };
}

function run(resultsDir, env) {
  assert.ok(existsSync(script), `scripts/dev/scrub-e2e-results.mjs is absent (${script})`);
  const base = { ...process.env };
  for (const k of ['WW_E2E_PASSWORD_FILE', 'WW_E2E_OPERATOR_PASSWORD_FILE', 'WW_MOBILE_E2E_PASSWORD', 'WW_E2E_TRACE']) delete base[k];
  const args = resultsDir === undefined ? [script] : [script, resultsDir];
  const r = spawnSync(process.execPath, args, { env: { ...base, ...env }, encoding: 'utf8', timeout: 60_000 });
  return { code: r.status, out: `${r.stdout ?? ''}\n${r.stderr ?? ''}` };
}

const envOf = (f, extra = {}) => ({ WW_E2E_PASSWORD_FILE: f.devFile, WW_E2E_OPERATOR_PASSWORD_FILE: f.opFile, ...extra });

function walk(dir) {
  const acc = [];
  for (const n of readdirSync(dir)) {
    const p = join(dir, n);
    if (statSync(p).isDirectory()) acc.push(...walk(p)); else acc.push(p);
  }
  return acc;
}
const count = (text, needle) => text.split(needle).length - 1;
function assertNoValueInOutput(out, values) {
  for (const v of values) assert.ok(!out.includes(v), 'the scrubber output contains a password value');
}

// the AC1 tree: a Playwright error-context page snapshot with the typed password, a log with the operator password,
// a nested JSON with both, a trace.zip at two depths
function writeAc1Tree(results) {
  const t1 = join(results, 'run15-walkthrough-desktop-sign-in');
  const t2 = join(results, 'nested', 'deeper');
  mkdirSync(t1, { recursive: true });
  mkdirSync(t2, { recursive: true });
  writeFileSync(join(t1, 'error-context.md'),
    '# Page snapshot\n\n```yaml\n- textbox "Email" [ref=e12]: tech@acme.test\n' +
    `- textbox "Password" [ref=e13]: ${DEV}\n- button "Sign in" [ref=e14]\n\`\`\`\n`);
  writeFileSync(join(results, 'runner.log'), `12:00:01 operator sign-in with ${OPERATOR}\n12:00:02 retry ${OPERATOR}\n`);
  writeFileSync(join(t2, 'report.json'), JSON.stringify({ fill: DEV, operator: OPERATOR, note: 'synthetic' }, null, 2));
  writeFileSync(join(t1, 'trace.zip'), Buffer.concat([Buffer.from('PK\x03\x04'), Buffer.from(DEV, 'utf8')]));
  writeFileSync(join(t2, 'trace.zip'), Buffer.concat([Buffer.from('PK\x03\x04'), Buffer.from(OPERATOR, 'utf8')]));
  return {
    md: join(t1, 'error-context.md'), log: join(results, 'runner.log'), json: join(t2, 'report.json'),
    zips: [join(t1, 'trace.zip'), join(t2, 'trace.zip')],
  };
}

test('FX16-6-AC1: error-context.md, a log and a nested json are scrubbed to [redacted]; trace.zip deleted; exit 0; output has no value', () => {
  const f = fixture();
  try {
    const p = writeAc1Tree(f.results);
    const r = run(f.results, envOf(f));
    assert.equal(r.code, 0, `expected exit 0, got ${r.code}`);
    assertNoValueInOutput(r.out, [DEV, OPERATOR]);
    for (const file of walk(f.results)) {
      const text = readFileSync(file, 'utf8');
      assert.ok(!text.includes(DEV) && !text.includes(OPERATOR), `a password value remains in ${relative(f.results, file)}`);
    }
    const md = readFileSync(p.md, 'utf8');
    assert.ok(md.includes('- textbox "Password" [ref=e13]: [redacted]'), 'error-context.md: the Password textbox line is not "[redacted]"');
    assert.ok(md.includes('tech@acme.test'), 'error-context.md: text other than the password was removed');
    assert.equal(count(readFileSync(p.log, 'utf8'), '[redacted]'), 2, 'runner.log: each operator value occurrence becomes [redacted]');
    const json = readFileSync(p.json, 'utf8');
    assert.equal(count(json, '[redacted]'), 2, 'nested report.json: both values become [redacted]');
    assert.doesNotThrow(() => JSON.parse(json), 'nested report.json is no longer valid JSON');
    for (const z of p.zips) assert.ok(!existsSync(z), `trace.zip not deleted: ${relative(f.results, z)}`);
  } finally { f.cleanup(); }
});

test('FX16-6-AC1: every listed text type (.md .txt .json .log .html .yml) is scrubbed', () => {
  const f = fixture();
  try {
    const exts = ['md', 'txt', 'json', 'log', 'html', 'yml'];
    for (const e of exts) writeFileSync(join(f.results, `sample.${e}`), e === 'json' ? JSON.stringify({ v: DEV }) : `a ${DEV} b ${OPERATOR} c`);
    const r = run(f.results, envOf(f));
    assert.equal(r.code, 0, `expected exit 0, got ${r.code}`);
    assertNoValueInOutput(r.out, [DEV, OPERATOR]);
    for (const e of exts) {
      const text = readFileSync(join(f.results, `sample.${e}`), 'utf8');
      assert.ok(!text.includes(DEV) && !text.includes(OPERATOR), `sample.${e} still holds a value`);
      assert.ok(text.includes('[redacted]'), `sample.${e} has no [redacted]`);
    }
  } finally { f.cleanup(); }
});

test('mobile: WW_MOBILE_E2E_PASSWORD (a value, not a file) is redacted too when set', () => {
  const f = fixture();
  try {
    writeFileSync(join(f.results, 'error-context.md'), `- textbox "ww-password": ${MOBILE}\n`);
    const r = run(f.results, envOf(f, { WW_MOBILE_E2E_PASSWORD: MOBILE }));
    assert.equal(r.code, 0, `expected exit 0, got ${r.code}`);
    assertNoValueInOutput(r.out, [DEV, OPERATOR, MOBILE]);
    const text = readFileSync(join(f.results, 'error-context.md'), 'utf8');
    assert.ok(!text.includes(MOBILE), 'the mobile password value remains');
    assert.ok(text.includes('[redacted]'), 'no [redacted] in place of the mobile value');
  } finally { f.cleanup(); }
});

test('FX16-6-AC2: a value inside a .bin (bytes) fails with exit 1 naming the file path, never the value', () => {
  const f = fixture();
  try {
    const sub = join(f.results, 'nested');
    mkdirSync(sub);
    const bin = join(sub, 'payload.bin');
    writeFileSync(bin, Buffer.concat([Buffer.from([0x00, 0x01, 0xff, 0x10]), Buffer.from(DEV, 'utf8'), Buffer.from([0x00, 0x02])]));
    writeFileSync(join(f.results, 'error-context.md'), `- textbox "Password": ${DEV}\n`);
    const r = run(f.results, envOf(f));
    assert.equal(r.code, 1, `expected exit 1, got ${r.code}`);
    assertNoValueInOutput(r.out, [DEV, OPERATOR]);
    const rel = relative(f.results, bin);
    const named = [bin, rel, rel.replace(/\\/g, '/'), bin.replace(/\\/g, '/')].some((s) => r.out.includes(s));
    assert.ok(named, `the output does not name the residual file (${rel})`);
    assert.ok(!readFileSync(join(f.results, 'error-context.md'), 'utf8').includes(DEV), 'the text file was not scrubbed before the residual re-scan');
  } finally { f.cleanup(); }
});

test('an empty results folder: exit 0', () => {
  const f = fixture();
  try {
    const r = run(f.results, envOf(f));
    assert.equal(r.code, 0, `expected exit 0, got ${r.code}`);
    assertNoValueInOutput(r.out, [DEV, OPERATOR]);
  } finally { f.cleanup(); }
});

test('replay: a second run on a scrubbed folder exits 0 and leaves the content unchanged', () => {
  const f = fixture();
  try {
    writeAc1Tree(f.results);
    const r1 = run(f.results, envOf(f));
    assert.equal(r1.code, 0, `first run: expected exit 0, got ${r1.code}`);
    const snap = () => Object.fromEntries(walk(f.results).map((p) => [relative(f.results, p), readFileSync(p, 'utf8')]));
    const after1 = snap();
    const r2 = run(f.results, envOf(f));
    assert.equal(r2.code, 0, `second run: expected exit 0, got ${r2.code}`);
    assert.deepEqual(snap(), after1, 'the second run changed the scrubbed content');
    assertNoValueInOutput(r2.out, [DEV, OPERATOR]);
  } finally { f.cleanup(); }
});

test('fail closed (spec silent, harness choice): a missing dev password file is non-zero and leaks nothing', () => {
  const f = fixture();
  try {
    writeFileSync(join(f.results, 'runner.log'), `x ${OPERATOR}\n`);
    const r = run(f.results, envOf(f, { WW_E2E_PASSWORD_FILE: join(f.root, 'secrets', 'no-such.pw') }));
    assert.notEqual(r.code, 0, 'a missing dev password file passed (exit 0)');
    assert.notEqual(r.code, null, 'the scrubber did not exit (timeout or signal)');
    assertNoValueInOutput(r.out, [DEV, OPERATOR]);
  } finally { f.cleanup(); }
});

test('fail closed (spec silent, harness choice): an unset WW_E2E_OPERATOR_PASSWORD_FILE is non-zero', () => {
  const f = fixture();
  try {
    const r = run(f.results, { WW_E2E_PASSWORD_FILE: f.devFile });
    assert.notEqual(r.code, 0, 'an unset operator password variable passed (exit 0)');
    assert.notEqual(r.code, null, 'the scrubber did not exit (timeout or signal)');
    assertNoValueInOutput(r.out, [DEV, OPERATOR]);
  } finally { f.cleanup(); }
});

test('usage: no results folder argument is non-zero', () => {
  const f = fixture();
  try {
    const r = run(undefined, envOf(f));
    assert.notEqual(r.code, 0, 'no argument passed (exit 0)');
    assert.notEqual(r.code, null, 'the scrubber did not exit (timeout or signal)');
  } finally { f.cleanup(); }
});
