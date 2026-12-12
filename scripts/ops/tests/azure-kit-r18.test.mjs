// Run 18 R3 (workstream D, Azure install kit, dry run only; QA red first, tests only).
//   node --test scripts/ops/tests/azure-kit-r18.test.mjs
// node:test + node:assert, Node built-ins only. NO network, NO cloud CLI, NO sign-in: a FAKE `az` (az, az.cmd, az.ps1) is first on PATH and
// writes a marker file if it is ever called; every case asserts it was not. FAKE inputs only (all-zero subscription, FAKE resource group).
// Interface under test (both scripts, from the R3 brief):
//   install.ps1 -ParametersFile <file> -ResourceGroup <name> -SubscriptionId <guid> [-ReleaseTarball <file>] [-WhatIf] [-NonInteractive] [-BicepPath <exe>]
//   install.sh  --parameters-file <file> --resource-group <name> --subscription <guid> [--release-tarball <file>] [--dry-run] [--non-interactive] [--bicep <exe>]
//   Dry run: validates every input, prints one "PLAN: " line per planned step (secrets as <generated, not shown>), ends with
//   "DRY RUN complete: nothing was deployed and nothing was signed in." and exits 0. Invalid input: exit 2, one "INVALID: " line per problem.
//   Non-interactive without dry run: exit 3 with a "REFUSED: " line. A parameter file with a password/secret/key parameter: exit 2.
// Every dry run here also passes the non-interactive switch (the demo chain does the same, F1996) so no prompt can wait on stdin.
// The lint tools (bicep, shellcheck, PSScriptAnalyzer) are NOT needed: the dry run must work on a machine without them.
// Expected red now: deploy/azure/install.ps1, install.sh and main.parameters.example.json do not exist yet.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync, writeFileSync, mkdirSync, mkdtempSync, rmSync, existsSync, chmodSync, readdirSync, statSync } from 'node:fs';
import { dirname, join, resolve, delimiter } from 'node:path';
import { tmpdir } from 'node:os';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const repo = resolve(here, '..', '..', '..');
const azureDir = join(repo, 'deploy', 'azure');
const ps1 = join(azureDir, 'install.ps1');
const sh = join(azureDir, 'install.sh');
const example = join(azureDir, 'main.parameters.example.json');

const FAKE_SUB = '00000000-0000-0000-0000-000000000000';
const FAKE_RG = 'rg-wwfake-r18';
const FINAL = 'DRY RUN complete: nothing was deployed and nothing was signed in.';
const isWin = process.platform === 'win32';
const gitBash = 'C:\\Program Files\\Git\\bin\\bash.exe';
const bashExe = isWin && existsSync(gitBash) ? gitBash : 'bash';
const psExe = isWin ? 'powershell.exe' : 'pwsh';

// ------------------------------------------------------------------------------------------------ helpers

/** A throwaway folder with a FAKE az (sh, cmd and ps1 forms) that appends to a marker file when called. */
function fakeBin(work) {
  const bin = join(work, 'fakebin');
  const marker = join(work, 'az-called.txt');
  mkdirSync(bin, { recursive: true });
  const markerFwd = marker.replace(/\\/g, '/');
  writeFileSync(join(bin, 'az'), `#!/bin/sh\necho "az $*" >> "${markerFwd}"\nexit 0\n`);
  chmodSync(join(bin, 'az'), 0o755);
  writeFileSync(join(bin, 'az.cmd'), `@echo off\r\necho az %*>>"${marker}"\r\nexit /b 0\r\n`);
  writeFileSync(join(bin, 'az.ps1'), `Add-Content -LiteralPath '${marker}' -Value ("az " + ($args -join ' '))\r\nexit 0\r\n`);
  return { bin, marker };
}

function withWork(fn) {
  const work = mkdtempSync(join(tmpdir(), 'ww-r18-azkit-'));
  try {
    return fn(work);
  } finally {
    rmSync(work, { recursive: true, force: true });
  }
}

/** Arguments for the shell's interface; opts: { params, rg, sub, dryRun, nonInteractive }. */
function args(shell, o) {
  const a = [];
  if (shell === 'ps1') {
    if (o.params !== undefined) a.push('-ParametersFile', o.params);
    a.push('-ResourceGroup', o.rg ?? FAKE_RG, '-SubscriptionId', o.sub ?? FAKE_SUB);
    if (o.dryRun) a.push('-WhatIf');
    if (o.nonInteractive) a.push('-NonInteractive');
  } else {
    if (o.params !== undefined) a.push('--parameters-file', o.params.replace(/\\/g, '/'));
    a.push('--resource-group', o.rg ?? FAKE_RG, '--subscription', o.sub ?? FAKE_SUB);
    if (o.dryRun) a.push('--dry-run');
    if (o.nonInteractive) a.push('--non-interactive');
  }
  return a;
}

/** Runs install.ps1 or install.sh with a FAKE az first on PATH; stdin closed; returns status, combined output lines and whether az ran. */
function run(shell, work, o) {
  const { bin, marker } = fakeBin(work);
  const env = { ...process.env, PATH: bin + delimiter + (process.env.PATH ?? ''), AZURE_CONFIG_DIR: join(work, 'azcfg'), NO_COLOR: '1' };
  const r = shell === 'ps1'
    ? spawnSync(psExe, ['-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', ps1, ...args('ps1', o)], { cwd: work, env, encoding: 'utf8', timeout: 180000, stdio: ['ignore', 'pipe', 'pipe'] })
    : spawnSync(bashExe, [sh.replace(/\\/g, '/'), ...args('sh', o)], { cwd: work, env, encoding: 'utf8', timeout: 180000, stdio: ['ignore', 'pipe', 'pipe'] });
  const output = `${r.stdout ?? ''}\n${r.stderr ?? ''}`;
  const lines = output.split(/\r?\n/).map((l) => l.trimEnd());
  return { status: r.status, error: r.error, output, lines, azCalled: existsSync(marker), azCalls: existsSync(marker) ? readFileSync(marker, 'utf8') : '' };
}

function requireKit(shell) {
  const script = shell === 'ps1' ? ps1 : sh;
  assert.ok(existsSync(script), `deploy/azure/install.${shell} is missing (Run 18 R3 kit not written yet)`);
  assert.ok(existsSync(example), 'deploy/azure/main.parameters.example.json is missing (Run 18 R3 kit not written yet)');
}

/** A temp copy of the example parameter file with edits applied to its parameters object. */
function editedParams(work, edit) {
  const p = JSON.parse(readFileSync(example, 'utf8'));
  edit(p.parameters);
  const file = join(work, `params-${Math.random().toString(36).slice(2, 8)}.json`);
  writeFileSync(file, JSON.stringify(p, null, 2));
  return file;
}

const planLines = (r) => r.lines.filter((l) => l.startsWith('PLAN: '));
const invalidLines = (r) => r.lines.filter((l) => l.startsWith('INVALID: '));
const lastLine = (r) => r.lines.filter((l) => l.trim().length > 0).at(-1);
const brief = (r) => `exit ${r.status}${r.error ? ` (${r.error.message})` : ''}\n${r.output.slice(0, 3000)}`;

// ------------------------------------------------------------------------------------------------ leak check

/** Every file under deploy/azure plus the given extra texts: any long token found here is known, not generated. */
function corpus(extra) {
  const texts = [...extra];
  const walk = (d) => {
    if (!existsSync(d)) return;
    for (const n of readdirSync(d)) {
      const f = join(d, n);
      if (statSync(f).isDirectory()) walk(f);
      else texts.push(readFileSync(f, 'utf8'));
    }
  };
  walk(azureDir);
  return texts.join('\n').toLowerCase();
}

/**
 * 20+ character runs of letters/digits that are not known text: not in the kit's own files or the inputs, after removing the work folder and
 * repository paths. Lower-case letter-only words (no digit, no capital) are words, never a generated secret. A generated password or key
 * has digits or mixed case, so it is reported.
 */
export function unknownLongTokens(output, known, paths) {
  let text = output;
  for (const p of paths) {
    for (const form of [p, p.replace(/\\/g, '/'), p.replace(/\\/g, '\\\\')]) text = text.split(form).join(' ');
  }
  const tokens = text.match(/[A-Za-z0-9]{20,}/g) ?? [];
  return [...new Set(tokens)].filter((t) => {
    if (/^[a-z]+$/.test(t)) return false;
    if (!/[0-9]/.test(t) && !(/[A-Z]/.test(t) && /[a-z]/.test(t))) return false;
    return !known.includes(t.toLowerCase());
  });
}

test('leak check control: a planted generated password is reported; known words and paths are not', () => {
  const known = 'containerappsenvironment wrenchwellfakeprefix'.toLowerCase();
  const out = [
    'PLAN: create ContainerAppsEnvironment for wrenchwellfakeprefix',
    'PLAN: read C:\\Users\\someone\\AppData\\Local\\Temp\\ww-r18-azkit-AbC123\\params-ab12cd.json',
    'PLAN: generate the database password <generated, not shown>',
  ].join('\n');
  assert.deepEqual(unknownLongTokens(out, known, ['C:\\Users\\someone\\AppData\\Local\\Temp\\ww-r18-azkit-AbC123']), []);
  const leaked = `${out}\nPLAN: owner password q8Zr2LmXv0Pt7Wn4Ks1Yb6Hd`;
  assert.deepEqual(unknownLongTokens(leaked, known, []), ['q8Zr2LmXv0Pt7Wn4Ks1Yb6Hd']);
  assert.deepEqual(unknownLongTokens('hex 3f9a0c1d2e4b5a6978f0e1d2c3b4a596 end', known, []), ['3f9a0c1d2e4b5a6978f0e1d2c3b4a596']);
});

// ------------------------------------------------------------------------------------------------ per-shell cases

for (const shell of ['ps1', 'sh']) {
  const name = `install.${shell}`;

  test(`${name} dry run with the example file: exit 0, PLAN steps in two-phase order, the final line, no az call, no secret leaked`, () => {
    requireKit(shell);
    withWork((work) => {
      const r = run(shell, work, { params: example, dryRun: true, nonInteractive: true });
      assert.equal(r.status, 0, brief(r));
      assert.equal(lastLine(r), FINAL, `the last line is "${FINAL}"\n${brief(r)}`);
      assert.equal(r.azCalled, false, `the dry run never calls az (called: ${r.azCalls})`);
      const plan = planLines(r);
      assert.ok(plan.length >= 5, `at least 5 PLAN lines (found ${plan.length})\n${brief(r)}`);
      assert.ok(plan.some((l) => /what-if/i.test(l)), 'a PLAN line mentions what-if');
      assert.ok(plan.some((l) => /deployment group create/i.test(l)), 'a PLAN line mentions deployment group create');
      // an image line names images and is not itself the infrastructure line (the registry may be mentioned there)
      const isImage = (l) => /\bimages?\b/i.test(l) && !/infrastructure/i.test(l);
      const infra = plan.findIndex((l) => /infrastructure/i.test(l));
      const images = plan.findIndex(isImage);
      assert.ok(infra >= 0, 'a PLAN line names the infrastructure phase');
      assert.ok(images >= 0, 'a PLAN line names the images step');
      assert.ok(infra < images, `infrastructure (line ${infra}) before images (line ${images})`);
      const lastImage = plan.length - 1 - [...plan].reverse().findIndex(isImage);
      assert.ok(plan.some((l, i) => i > lastImage && /\bapps?\b/i.test(l)), 'a PLAN line for the apps comes after the images');
      assert.ok(plan.some((l) => l.includes('<generated, not shown>')), 'the generated secrets are shown as <generated, not shown>');
      const known = corpus([FAKE_RG, FAKE_SUB, FINAL]);
      const leaks = unknownLongTokens(r.output, known, [work, repo, tmpdir()]);
      assert.deepEqual(leaks, [], 'no unknown long token (a generated secret) in the output');
    });
  });

  test(`${name} invalid name prefix "Ww_!": exit 2, INVALID line naming namePrefix, no az call`, () => {
    requireKit(shell);
    withWork((work) => {
      const params = editedParams(work, (p) => { p.namePrefix = { value: 'Ww_!' }; });
      const r = run(shell, work, { params, dryRun: true, nonInteractive: true });
      assert.equal(r.status, 2, brief(r));
      assert.ok(invalidLines(r).some((l) => l.includes('namePrefix')), `an INVALID line names namePrefix\n${brief(r)}`);
      assert.ok(!r.lines.includes(FINAL), 'no DRY RUN complete line');
      assert.equal(r.azCalled, false, 'no az call');
    });
  });

  test(`${name} invalid public hostname: exit 2, INVALID line naming publicHostname`, () => {
    requireKit(shell);
    withWork((work) => {
      const params = editedParams(work, (p) => { p.publicHostname = { value: 'bad host..fake.example.com' }; });
      const r = run(shell, work, { params, dryRun: true, nonInteractive: true });
      assert.equal(r.status, 2, brief(r));
      assert.ok(invalidLines(r).some((l) => l.includes('publicHostname')), `an INVALID line names publicHostname\n${brief(r)}`);
      assert.equal(r.azCalled, false, 'no az call');
    });
  });

  test(`${name} apiMaxReplicas below apiMinReplicas: exit 2 with an INVALID line`, () => {
    requireKit(shell);
    withWork((work) => {
      const params = editedParams(work, (p) => { p.apiMinReplicas = { value: 3 }; p.apiMaxReplicas = { value: 2 }; });
      const r = run(shell, work, { params, dryRun: true, nonInteractive: true });
      assert.equal(r.status, 2, brief(r));
      assert.ok(invalidLines(r).some((l) => /apiMaxReplicas|apiMinReplicas/.test(l)), `an INVALID line names the replica settings\n${brief(r)}`);
      assert.equal(r.azCalled, false, 'no az call');
    });
  });

  test(`${name} a parameter file carrying a postgresAdminPassword: exit 2, the value is never printed`, () => {
    requireKit(shell);
    withWork((work) => {
      const value = 'FAKE-planted-pw-r18-Zq7';
      const params = editedParams(work, (p) => { p.postgresAdminPassword = { value }; });
      const r = run(shell, work, { params, dryRun: true, nonInteractive: true });
      assert.equal(r.status, 2, brief(r));
      assert.ok(invalidLines(r).some((l) => l.includes('postgresAdminPassword')), `an INVALID line names postgresAdminPassword\n${brief(r)}`);
      assert.ok(!r.output.includes(value), 'the planted value is not printed');
      assert.equal(r.azCalled, false, 'no az call');
    });
  });

  test(`${name} non-interactive without dry run: exit 3, REFUSED line, no az call`, () => {
    requireKit(shell);
    withWork((work) => {
      const r = run(shell, work, { params: example, dryRun: false, nonInteractive: true });
      assert.equal(r.status, 3, brief(r));
      assert.ok(r.lines.some((l) => l.startsWith('REFUSED: ')), `a REFUSED line\n${brief(r)}`);
      assert.ok(!r.lines.includes(FINAL), 'no DRY RUN complete line');
      assert.equal(r.azCalled, false, `no az call (called: ${r.azCalls})`);
    });
  });

  test(`${name} missing parameters file: exit 2 with an INVALID line`, () => {
    requireKit(shell);
    withWork((work) => {
      const r = run(shell, work, { params: join(work, 'no-such-params.json'), dryRun: true, nonInteractive: true });
      assert.equal(r.status, 2, brief(r));
      assert.ok(invalidLines(r).length >= 1, `an INVALID line\n${brief(r)}`);
      assert.equal(r.azCalled, false, 'no az call');
    });
  });
}
