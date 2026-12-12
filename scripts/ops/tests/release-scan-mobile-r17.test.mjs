// Run 17 R4, S17-2 (security review, Medium, Confirmed; QA red first, tests only, grounded at 89d6c1fd): the release scan never audits mobile/.
//   node --test scripts/ops/tests/release-scan-mobile-r17.test.mjs
// node:test + node:assert, Node built-ins only; no network. Two layers:
//  1. Static: scripts/ops/release-scan.sh runs `npm audit --omit=dev --json` in mobile/ as well as frontend/, hands the mobile JSON to the gate
//     (scripts/ops/lib/release-gate.mjs) with the same exceptions file (scripts/ops/vuln-exceptions.txt by default), and the report names the
//     mobile result; scripts/ops/release-gate.sh still runs release-scan.sh (so the gate inherits the mobile audit) (control).
//  2. Behaviour (offline, the release-scan.test.sh pattern): fake `dotnet` and `npm` first on PATH print fixtures; npm answers per working
//     directory (frontend clean; mobile with one high advisory in node-forge) and logs every call. The scan runs in a throwaway repository root
//     under bash. Expected: an `npm audit` call in mobile/; the mobile high blocks (exit 1) without an exception; a valid exception line for
//     node-forge in the exceptions file clears it (exit 0); the report mentions mobile. Skipped (not failed) when bash is not available.
// Expected red on 89d6c1fd: release-scan.sh:38-40 runs npm only in frontend/, so no mobile audit is run, the mobile high never blocks and the
// static checks fail.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync, writeFileSync, mkdirSync, mkdtempSync, rmSync, chmodSync, existsSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { tmpdir } from 'node:os';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const repo = resolve(here, '..', '..', '..');
const scanPath = join(repo, 'scripts', 'ops', 'release-scan.sh');
const gatePath = join(repo, 'scripts', 'ops', 'release-gate.sh');

/** The script text without comment lines (a # at the start of a line, after optional spaces). */
const code = (p) => readFileSync(p, 'utf8').split(/\r?\n/).filter((l) => !/^\s*#/.test(l)).join('\n');

// ---------------------------------------------------------------------------------------------------------- 1. static

test('S17-2 static: release-scan.sh runs npm audit --omit=dev --json in mobile/', () => {
  const s = code(scanPath);
  assert.match(s, /cd\s+["']?mobile["']?[^\n]*npm\s+audit[^\n]*--omit=dev[^\n]*--json/, 'a `cd mobile && npm audit --omit=dev --json` call (or equivalent on one line)');
});

test('S17-2 static: the mobile audit JSON reaches the release gate (same exceptions file)', () => {
  const s = code(scanPath);
  const gateCalls = [...s.matchAll(/node\s+"\$gate_script"[^\n]*/g)].map((m) => m[0]);
  assert.ok(gateCalls.length > 0, 'the gate is called');
  const mobileJson = /mobile[\w.-]*\.json/;
  assert.ok(gateCalls.some((c) => mobileJson.test(c)), `a gate call passes the mobile audit JSON (the exceptions are checked in the behaviour tests): ${gateCalls.join(' || ')}`);
  assert.ok(gateCalls.every((c) => /\$exceptions|\$\{exceptions\}/.test(c)), 'every gate call reads the same exceptions file');
});

test('S17-2 static: the report names the mobile audit result', () => {
  const s = code(scanPath);
  assert.match(s, /npm \(mobile[^\n]*\)/i, 'a report line such as "- npm (mobile, production): ..."');
});

test('S17-2 control: the default exceptions file is scripts/ops/vuln-exceptions.txt and it exists', () => {
  assert.match(code(scanPath), /exceptions="scripts\/ops\/vuln-exceptions\.txt"/);
  assert.ok(existsSync(join(repo, 'scripts', 'ops', 'vuln-exceptions.txt')));
});

test('S17-2 control: release-gate.sh runs release-scan.sh by default (the gate inherits the mobile audit)', () => {
  assert.match(code(gatePath), /scan_cmd="\$\(cd "\$\(dirname "\$0"\)" && pwd\)\/release-scan\.sh"/);
});

// ---------------------------------------------------------------------------------------------------------- 2. behaviour (offline)

const bash = (() => {
  const r = spawnSync('bash', ['-c', 'echo ok'], { encoding: 'utf8' });
  return r.status === 0 && r.stdout.trim() === 'ok';
})();

const clean = { auditReportVersion: 2, vulnerabilities: {}, metadata: { vulnerabilities: { info: 0, low: 0, moderate: 0, high: 0, critical: 0, total: 0 } } };
const mobileHigh = {
  auditReportVersion: 2,
  vulnerabilities: {
    'node-forge': { name: 'node-forge', severity: 'high', via: [{ source: 1, name: 'node-forge', title: 'Signature forgery (synthetic)', url: 'https://github.com/advisories/GHSA-r17r-4mob-ilex', severity: 'high' }] },
  },
  metadata: { vulnerabilities: { info: 0, low: 0, moderate: 0, high: 1, critical: 0, total: 1 } },
};
const cleanDotnet = 'The given project `Wrenchwell.Api` has no vulnerable packages given the current sources.\n';

/** A throwaway root (backend/Wrenchwell.sln with one project, frontend/ and mobile/ package.json) and fake dotnet/npm; runs the scan. */
function runScan(exceptions) {
  const work = mkdtempSync(join(tmpdir(), 'r17r4-scan-'));
  try {
    const bin = join(work, 'bin');
    const root = join(work, 'root');
    const fx = join(work, 'fx');
    for (const d of [bin, join(root, 'backend'), join(root, 'frontend'), join(root, 'mobile'), fx]) mkdirSync(d, { recursive: true });
    writeFileSync(join(root, 'backend', 'Wrenchwell.sln'), [
      'Microsoft Visual Studio Solution File, Format Version 12.00',
      'Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Wrenchwell.Api", "src\\Wrenchwell.Api\\Wrenchwell.Api.csproj", "{5E514F26-B8B5-4A86-B355-72B14D07FE0F}"',
      'EndProject', ''].join('\r\n'));
    writeFileSync(join(root, 'frontend', 'package.json'), '{}');
    writeFileSync(join(root, 'mobile', 'package.json'), '{}');
    writeFileSync(join(fx, 'dotnet_vuln.txt'), cleanDotnet);
    writeFileSync(join(fx, 'npm_audit_frontend.json'), JSON.stringify(clean));
    writeFileSync(join(fx, 'npm_audit_mobile.json'), JSON.stringify(mobileHigh));
    writeFileSync(join(fx, 'exceptions.txt'), exceptions + '\n');
    writeFileSync(join(bin, 'dotnet'), '#!/usr/bin/env bash\ncase "$*" in *--vulnerable*) cat "$FX/dotnet_vuln.txt" ;; esac\nexit 0\n');
    writeFileSync(join(bin, 'npm'), [
      '#!/usr/bin/env bash',
      'echo "$(basename "$PWD") $*" >> "$FX/npm_calls.log"',
      'case "$1" in',
      '  audit) if [ "$(basename "$PWD")" = mobile ]; then cat "$FX/npm_audit_mobile.json"; exit 1; else cat "$FX/npm_audit_frontend.json"; exit 0; fi ;;',
      '  *) exit 0 ;;',
      'esac', ''].join('\n'));
    chmodSync(join(bin, 'dotnet'), 0o755);
    chmodSync(join(bin, 'npm'), 0o755);
    const toPosix = (p) => p.replace(/\\/g, '/').replace(/^([A-Za-z]):/, (_, d) => `/${d.toLowerCase()}`);
    const script = `cd "${toPosix(root)}" && FX="${toPosix(fx)}" PATH="${toPosix(bin)}:$PATH" bash "${toPosix(scanPath)}" --report "${toPosix(join(fx, 'report.md'))}" --exceptions "${toPosix(join(fx, 'exceptions.txt'))}"`;
    const r = spawnSync('bash', ['-c', script], { encoding: 'utf8' });
    const calls = existsSync(join(fx, 'npm_calls.log')) ? readFileSync(join(fx, 'npm_calls.log'), 'utf8') : '';
    const report = existsSync(join(fx, 'report.md')) ? readFileSync(join(fx, 'report.md'), 'utf8') : '';
    return { status: r.status, out: `${r.stdout}\n${r.stderr}`, calls, report };
  } finally {
    rmSync(work, { recursive: true, force: true });
  }
}

test('S17-2 behaviour: the scan runs npm audit in mobile/', { skip: !bash && 'bash not available' }, () => {
  const r = runScan('# no exceptions');
  assert.match(r.calls, /^frontend audit/m, `control: the frontend audit runs (calls: ${r.calls}; output: ${r.out})`);
  assert.match(r.calls, /^mobile audit\b[^\n]*--omit=dev/m, `an npm audit --omit=dev call in mobile/ (calls: ${r.calls})`);
});

test('S17-2 behaviour: a high mobile finding without an exception blocks the release (exit 1)', { skip: !bash && 'bash not available' }, () => {
  const r = runScan('# no exceptions');
  assert.equal(r.status, 1, `the mobile node-forge high blocks: exit ${r.status}; output: ${r.out}`);
  assert.match(r.report, /node-forge/, 'the report names the blocking mobile package');
  assert.match(r.report, /mobile/i, 'the report names the mobile audit');
});

test('S17-2 behaviour: a valid exception line for the mobile package clears it (exit 0)', { skip: !bash && 'bash not available' }, () => {
  const r = runScan('node-forge | orchestrator | mobile build tooling only (synthetic R17 R4) | 2099-12-31');
  assert.equal(r.status, 0, `the excused mobile finding passes: exit ${r.status}; output: ${r.out}`);
  assert.match(r.calls, /^mobile audit/m, 'and the mobile audit did run (not a pass by omission)');
});
