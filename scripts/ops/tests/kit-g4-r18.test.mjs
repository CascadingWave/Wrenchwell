// Run 18 Gate 4 fix loop (Compliance/Security findings G4-D3, G4-E2, G4-A1): install-script dry runs. QA red first, tests only.
//   node --test scripts/ops/tests/kit-g4-r18.test.mjs
// node:test + node:assert, Node built-ins only. NO network, NO cloud CLI, NO sign-in: FAKE az / aws / terraform / docker (sh, .cmd, .ps1)
// are first on PATH and append to a marker file if ever called; every dry run asserts none was. FAKE inputs only (the kits' example files,
// subscription 00000000-0000-0000-0000-000000000000, account 000000000000).
// Helpers are copied from azure-kit-r18.test.mjs / aws-kit-r18.test.mjs on purpose: importing those files would run their tests too.
// What is checked (the real-path code is checked structurally in Run18Gate4KitTests):
//   G4-D3 / G4-E2  every dry run's PLAN says the database passwords are generated on the FIRST install and REUSED on a rerun (a rerun
//                  must not rotate them: the roles keep the old values).
//   G4-A1          the Azure dry runs plan the Front Door edge key (X-WW-Edge-Key) as a generated value that is never shown.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { writeFileSync, mkdirSync, mkdtempSync, rmSync, existsSync, chmodSync, readFileSync } from 'node:fs';
import { dirname, join, resolve, delimiter } from 'node:path';
import { tmpdir } from 'node:os';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const repo = resolve(here, '..', '..', '..');
const isWin = process.platform === 'win32';
const gitBash = 'C:\\Program Files\\Git\\bin\\bash.exe';
const bashExe = isWin && existsSync(gitBash) ? gitBash : 'bash';
const psExe = isWin ? 'powershell.exe' : 'pwsh';
const FINAL = 'DRY RUN complete: nothing was deployed and nothing was signed in.';

const KITS = {
  azure: {
    dir: join(repo, 'deploy', 'azure'),
    example: 'main.parameters.example.json',
    tools: ['az', 'docker'],
    args: (shell, example) => (shell === 'ps1'
      ? ['-ParametersFile', example, '-ResourceGroup', 'rg-wwfake-r18', '-SubscriptionId', '00000000-0000-0000-0000-000000000000', '-WhatIf', '-NonInteractive']
      : ['--parameters-file', example.replace(/\\/g, '/'), '--resource-group', 'rg-wwfake-r18', '--subscription', '00000000-0000-0000-0000-000000000000', '--dry-run', '--non-interactive']),
  },
  aws: {
    dir: join(repo, 'deploy', 'aws'),
    example: 'terraform.tfvars.example.json',
    tools: ['aws', 'terraform', 'docker'],
    args: (shell, example) => (shell === 'ps1'
      ? ['-VarFile', example, '-AccountId', '000000000000', '-WhatIf', '-NonInteractive']
      : ['--var-file', example.replace(/\\/g, '/'), '--account-id', '000000000000', '--dry-run', '--non-interactive']),
  },
};

/** FAKE tools (sh, cmd and ps1 forms) that append "<tool> <args>" to a marker file when called. */
function fakeBin(work, tools) {
  const bin = join(work, 'fakebin');
  const marker = join(work, 'tool-called.txt');
  mkdirSync(bin, { recursive: true });
  const markerFwd = marker.replace(/\\/g, '/');
  for (const tool of tools) {
    writeFileSync(join(bin, tool), `#!/bin/sh\necho "${tool} $*" >> "${markerFwd}"\nexit 0\n`);
    chmodSync(join(bin, tool), 0o755);
    writeFileSync(join(bin, `${tool}.cmd`), `@echo off\r\necho ${tool} %*>>"${marker}"\r\nexit /b 0\r\n`);
    writeFileSync(join(bin, `${tool}.ps1`), `Add-Content -LiteralPath '${marker}' -Value ("${tool} " + ($args -join ' '))\r\nexit 0\r\n`);
  }
  return { bin, marker };
}

/** One dry run of a kit's installer (stdin closed, FAKE tools first on PATH, cloud config pointed into a throwaway folder). */
function dryRun(kitName, shell) {
  const kit = KITS[kitName];
  const script = join(kit.dir, `install.${shell}`);
  const example = join(kit.dir, kit.example);
  assert.ok(existsSync(script), `deploy/${kitName}/install.${shell} exists`);
  assert.ok(existsSync(example), `deploy/${kitName}/${kit.example} exists`);
  const work = mkdtempSync(join(tmpdir(), `ww-r18g4-${kitName}-`));
  try {
    const { bin, marker } = fakeBin(work, kit.tools);
    const env = {
      ...process.env,
      PATH: bin + delimiter + (process.env.PATH ?? ''),
      AZURE_CONFIG_DIR: join(work, 'azcfg'),
      AWS_CONFIG_FILE: join(work, 'aws-config-none'),
      AWS_SHARED_CREDENTIALS_FILE: join(work, 'aws-credentials-none'),
      AWS_EC2_METADATA_DISABLED: 'true',
      TF_IN_AUTOMATION: '1',
      NO_COLOR: '1',
    };
    for (const k of ['AWS_PROFILE', 'AWS_ACCESS_KEY_ID', 'AWS_SECRET_ACCESS_KEY', 'AWS_SESSION_TOKEN']) delete env[k];
    const a = kit.args(shell, example);
    const r = shell === 'ps1'
      ? spawnSync(psExe, ['-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', script, ...a], { cwd: work, env, encoding: 'utf8', timeout: 180000, stdio: ['ignore', 'pipe', 'pipe'] })
      : spawnSync(bashExe, [script.replace(/\\/g, '/'), ...a], { cwd: work, env, encoding: 'utf8', timeout: 180000, stdio: ['ignore', 'pipe', 'pipe'] });
    const output = `${r.stdout ?? ''}\n${r.stderr ?? ''}`;
    const lines = output.split(/\r?\n/).map((l) => l.trimEnd());
    return { status: r.status, error: r.error, output, lines, toolCalls: existsSync(marker) ? readFileSync(marker, 'utf8') : '' };
  } finally {
    rmSync(work, { recursive: true, force: true });
  }
}

const planLines = (r) => r.lines.filter((l) => l.startsWith('PLAN: '));
const brief = (r) => `exit ${r.status}${r.error ? ` (${r.error.message})` : ''}\n${r.output.slice(0, 3000)}`;

/** The PLAN line that generates the passwords must say they are made on the first install and reused (kept) on a rerun. */
export function passwordReuseProblems(plan) {
  const gen = plan.filter((l) => /password/i.test(l) && /generat/i.test(l));
  if (gen.length === 0) return ['no PLAN line generates the database passwords'];
  return gen.some((l) => /first install/i.test(l) && /(reused|kept|reuse|keeps)/i.test(l))
    ? []
    : [`the password PLAN line does not say "generated on the first install, reused on a rerun": ${gen[0]}`];
}

/** Azure only: a PLAN line generates the Front Door edge key (X-WW-Edge-Key) and does not show it. */
export function edgeKeyProblems(plan) {
  const lines = plan.filter((l) => /edge[ -]?key|X-WW-Edge-Key/i.test(l));
  if (lines.length === 0) return ['no PLAN line for the Front Door edge key (X-WW-Edge-Key)'];
  return lines.some((l) => /generat/i.test(l) && /not shown/i.test(l)) ? [] : [`the edge key PLAN line does not say it is generated and not shown: ${lines[0]}`];
}

// ------------------------------------------------------------------------------------------------ planted controls

test('controls: the password reuse matcher reports today\'s PLAN line and passes the reuse wording', () => {
  assert.equal(passwordReuseProblems(['PLAN: generate four database passwords (32 letters and digits each): <generated, not shown>']).length, 1);
  assert.equal(passwordReuseProblems(['PLAN: az group create --name rg']).length, 1);
  assert.deepEqual(passwordReuseProblems(['PLAN: database passwords: generated on the first install (32 letters and digits, <generated, not shown>) and reused from Key Vault on a rerun']), []);
});

test('controls: the edge key matcher reports a missing or shown key and passes the generated-not-shown wording', () => {
  assert.equal(edgeKeyProblems(['PLAN: generate four database passwords']).length, 1);
  assert.equal(edgeKeyProblems(['PLAN: the edge key X-WW-Edge-Key is abc123']).length, 1);
  assert.deepEqual(edgeKeyProblems(['PLAN: generate the Front Door edge key (X-WW-Edge-Key): <generated, not shown>, kept in Key Vault']), []);
});

// ------------------------------------------------------------------------------------------------ the four dry runs

for (const kitName of ['azure', 'aws']) {
  for (const shell of ['ps1', 'sh']) {
    test(`G4-D3/E2: ${kitName} install.${shell} dry run plans passwords generated on the first install and reused on a rerun (no tool called)`, () => {
      const r = dryRun(kitName, shell);
      assert.equal(r.status, 0, brief(r));
      assert.equal(r.toolCalls, '', `no cloud tool is called in a dry run: ${r.toolCalls}`);
      assert.ok(r.lines.includes(FINAL), brief(r));
      const p = passwordReuseProblems(planLines(r));
      assert.deepEqual(p, [], `${p.join('; ')}\n${brief(r)}`);
    });
  }
}

for (const shell of ['ps1', 'sh']) {
  test(`G4-A1: azure install.${shell} dry run plans the Front Door edge key as generated and not shown`, () => {
    const r = dryRun('azure', shell);
    assert.equal(r.status, 0, brief(r));
    const p = edgeKeyProblems(planLines(r));
    assert.deepEqual(p, [], `${p.join('; ')}\n${brief(r)}`);
  });
}
