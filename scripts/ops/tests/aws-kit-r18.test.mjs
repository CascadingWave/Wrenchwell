// Run 18 R4 (workstream E, AWS install kit, dry run only; QA red first, tests only).
//   node --test scripts/ops/tests/aws-kit-r18.test.mjs
// node:test + node:assert, Node built-ins only. NO network, NO cloud CLI, NO sign-in: FAKE `aws`, `terraform` and `docker` (each as a sh
// script, .cmd and .ps1) are first on PATH and write a marker line if they are ever called; every case asserts none was. FAKE inputs only
// (account 000000000000, the example variable file with FAKE values).
// Interface under test (both scripts, from the R4 brief, F2000 behaviour as in the Azure kit):
//   install.ps1 -VarFile <json> -AccountId <12 digits> [-ReleaseTarball <file>] [-WhatIf] [-NonInteractive]
//   install.sh  --var-file <json> --account-id <12 digits> [--release-tarball <file>] [--dry-run] [--non-interactive]
//   Dry run: validates every input, prints one "PLAN: " line per planned step (secrets as <generated, not shown>), ends with
//   "DRY RUN complete: nothing was deployed and nothing was signed in." and exits 0; never calls aws, terraform or docker.
//   PLAN order: terraform apply enable_apps=false (infrastructure) -> secrets put and images pushed -> terraform apply enable_apps=true
//   (apps) -> tools task bootstrap-managed -> migrate -> bootstrap-verify.
//   Invalid input: exit 2, one "INVALID: " line per problem naming the variable. A var file carrying a password/secret/token: exit 2, the value
//   never printed. Missing var file: exit 2. Non-interactive without dry run: exit 3 with a "REFUSED: " line.
// Every dry run here also passes the non-interactive switch so no prompt can wait on stdin.
// terraform, tflint and the linters are NOT needed: the dry run must work on a machine without them (F2004).
// Expected red now: deploy/aws/install.ps1, install.sh and terraform.tfvars.example.json do not exist yet.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync, writeFileSync, mkdirSync, mkdtempSync, rmSync, existsSync, chmodSync, readdirSync, statSync } from 'node:fs';
import { dirname, join, resolve, delimiter } from 'node:path';
import { tmpdir } from 'node:os';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const repo = resolve(here, '..', '..', '..');
const awsDir = join(repo, 'deploy', 'aws');
const ps1 = join(awsDir, 'install.ps1');
const sh = join(awsDir, 'install.sh');
const example = join(awsDir, 'terraform.tfvars.example.json');

const FAKE_ACCOUNT = '000000000000';
const FINAL = 'DRY RUN complete: nothing was deployed and nothing was signed in.';
const TOOLS = ['aws', 'terraform', 'docker'];
const isWin = process.platform === 'win32';
const gitBash = 'C:\\Program Files\\Git\\bin\\bash.exe';
const bashExe = isWin && existsSync(gitBash) ? gitBash : 'bash';
const psExe = isWin ? 'powershell.exe' : 'pwsh';

// ------------------------------------------------------------------------------------------------ helpers

/** A throwaway folder with FAKE aws, terraform and docker (sh, cmd and ps1 forms) that append to one marker file when called. */
function fakeBin(work) {
  const bin = join(work, 'fakebin');
  const marker = join(work, 'tool-called.txt');
  mkdirSync(bin, { recursive: true });
  const markerFwd = marker.replace(/\\/g, '/');
  for (const tool of TOOLS) {
    writeFileSync(join(bin, tool), `#!/bin/sh\necho "${tool} $*" >> "${markerFwd}"\nexit 0\n`);
    chmodSync(join(bin, tool), 0o755);
    writeFileSync(join(bin, `${tool}.cmd`), `@echo off\r\necho ${tool} %*>>"${marker}"\r\nexit /b 0\r\n`);
    writeFileSync(join(bin, `${tool}.ps1`), `Add-Content -LiteralPath '${marker}' -Value ("${tool} " + ($args -join ' '))\r\nexit 0\r\n`);
  }
  return { bin, marker };
}

function withWork(fn) {
  const work = mkdtempSync(join(tmpdir(), 'ww-r18-awskit-'));
  try {
    return fn(work);
  } finally {
    rmSync(work, { recursive: true, force: true });
  }
}

/** Arguments for the shell's interface; opts: { vars, account, dryRun, nonInteractive }. */
function args(shell, o) {
  const a = [];
  if (shell === 'ps1') {
    if (o.vars !== undefined) a.push('-VarFile', o.vars);
    a.push('-AccountId', o.account ?? FAKE_ACCOUNT);
    if (o.dryRun) a.push('-WhatIf');
    if (o.nonInteractive) a.push('-NonInteractive');
  } else {
    if (o.vars !== undefined) a.push('--var-file', o.vars.replace(/\\/g, '/'));
    a.push('--account-id', o.account ?? FAKE_ACCOUNT);
    if (o.dryRun) a.push('--dry-run');
    if (o.nonInteractive) a.push('--non-interactive');
  }
  return a;
}

/** Runs install.ps1 or install.sh with the FAKE tools first on PATH and AWS config pointed into the work folder; stdin closed. */
function run(shell, work, o) {
  const { bin, marker } = fakeBin(work);
  const env = {
    ...process.env,
    PATH: bin + delimiter + (process.env.PATH ?? ''),
    AWS_CONFIG_FILE: join(work, 'aws-config-none'),
    AWS_SHARED_CREDENTIALS_FILE: join(work, 'aws-credentials-none'),
    AWS_EC2_METADATA_DISABLED: 'true',
    TF_IN_AUTOMATION: '1',
    NO_COLOR: '1',
  };
  for (const k of ['AWS_PROFILE', 'AWS_ACCESS_KEY_ID', 'AWS_SECRET_ACCESS_KEY', 'AWS_SESSION_TOKEN']) delete env[k];
  const r = shell === 'ps1'
    ? spawnSync(psExe, ['-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', ps1, ...args('ps1', o)], { cwd: work, env, encoding: 'utf8', timeout: 180000, stdio: ['ignore', 'pipe', 'pipe'] })
    : spawnSync(bashExe, [sh.replace(/\\/g, '/'), ...args('sh', o)], { cwd: work, env, encoding: 'utf8', timeout: 180000, stdio: ['ignore', 'pipe', 'pipe'] });
  const output = `${r.stdout ?? ''}\n${r.stderr ?? ''}`;
  const lines = output.split(/\r?\n/).map((l) => l.trimEnd());
  const called = existsSync(marker);
  return { status: r.status, error: r.error, output, lines, toolCalled: called, toolCalls: called ? readFileSync(marker, 'utf8') : '' };
}

function requireKit(shell) {
  const script = shell === 'ps1' ? ps1 : sh;
  assert.ok(existsSync(script), `deploy/aws/install.${shell} is missing (Run 18 R4 kit not written yet)`);
  assert.ok(existsSync(example), 'deploy/aws/terraform.tfvars.example.json is missing (Run 18 R4 kit not written yet)');
}

/** A temp copy of the example variable file (a plain JSON object of variable values) with edits applied. */
function editedVars(work, edit) {
  const v = JSON.parse(readFileSync(example, 'utf8'));
  edit(v);
  const file = join(work, `vars-${Math.random().toString(36).slice(2, 8)}.json`);
  writeFileSync(file, JSON.stringify(v, null, 2));
  return file;
}

const planLines = (r) => r.lines.filter((l) => l.startsWith('PLAN: '));
const invalidLines = (r) => r.lines.filter((l) => l.startsWith('INVALID: '));
const lastLine = (r) => r.lines.filter((l) => l.trim().length > 0).at(-1);
const brief = (r) => `exit ${r.status}${r.error ? ` (${r.error.message})` : ''}\n${r.output.slice(0, 3000)}`;

// ------------------------------------------------------------------------------------------------ plan order

/**
 * Indexes of the ordered PLAN steps, -1 when a step is missing. infra: terraform apply with enable_apps=false; secrets: a line that puts or
 * stores secrets (not a terraform apply line); images: a line that pushes images; apps: terraform apply with enable_apps=true; then the tools
 * task steps bootstrap-managed, migrate and bootstrap-verify, each searched after the one before.
 */
export function planOrder(plan) {
  const isApply = (l, v) => /terraform\b[^\n]*\bapply\b/i.test(l) && new RegExp(`enable_apps\\s*=\\s*${v}\\b`, 'i').test(l);
  const infra = plan.findIndex((l) => isApply(l, 'false'));
  const secrets = plan.findIndex((l) => !/terraform\b[^\n]*\bapply\b/i.test(l) && /secret/i.test(l) && /\b(put|puts|store|stores|write|writes|put-secret-value)\b/i.test(l));
  const images = plan.findIndex((l) => /\bimages?\b/i.test(l) && /\bpush(es|ed)?\b/i.test(l));
  const apps = plan.findIndex((l) => isApply(l, 'true'));
  const after = (start, re) => (start < 0 ? -1 : plan.findIndex((l, i) => i > start && re.test(l)));
  const bootstrap = after(apps, /bootstrap-managed/);
  const migrate = after(bootstrap, /\bmigrate\b/);
  const verify = after(migrate, /bootstrap-verify/);
  return { infra, secrets, images, apps, bootstrap, migrate, verify };
}

/** Every ordering problem of a PLAN (empty = the order the brief asks for). */
export function planOrderProblems(plan) {
  const o = planOrder(plan);
  const problems = [];
  for (const [k, v] of Object.entries(o)) if (v < 0) problems.push(`no PLAN line for ${k}`);
  if (problems.length > 0) return problems;
  if (!(o.infra < o.secrets)) problems.push(`infrastructure (${o.infra}) before secrets (${o.secrets})`);
  if (!(o.infra < o.images)) problems.push(`infrastructure (${o.infra}) before images (${o.images})`);
  if (!(o.secrets < o.apps && o.images < o.apps)) problems.push(`secrets (${o.secrets}) and images (${o.images}) before apps (${o.apps})`);
  return problems;
}

test('plan order control: the brief order passes; swapped or missing steps are reported', () => {
  const good = [
    'PLAN: terraform init (local state in the deploy folder)',
    'PLAN: terraform apply -var enable_apps=false (infrastructure: network, database, buckets, registry)',
    'PLAN: aws secretsmanager put-secret-value ww-owner <generated, not shown>',
    'PLAN: put the secrets ww-app and ww-operator <generated, not shown>',
    'PLAN: docker push the images api, worker, web, tools to the registry',
    'PLAN: terraform apply -var enable_apps=true (apps)',
    'PLAN: run the tools task bootstrap-managed',
    'PLAN: run the tools task migrate',
    'PLAN: run the tools task bootstrap-verify',
  ];
  assert.deepEqual(planOrderProblems(good), []);
  const swapped = [good[0], good[5], good[2], good[3], good[4], good[1], good[6], good[7], good[8]];
  assert.ok(planOrderProblems(swapped).length > 0, 'apps before infrastructure is reported');
  const toolsFirst = [good[6], good[7], good[8], ...good.slice(0, 6)];
  assert.ok(planOrderProblems(toolsFirst).some((p) => p.includes('bootstrap')), 'tools steps before the apps are reported');
  assert.ok(planOrderProblems(good.filter((l) => !/push/.test(l))).some((p) => p.includes('images')), 'a missing image step is reported');
  const imagesLate = [good[0], good[1], good[2], good[3], good[5], good[4], good[6], good[7], good[8]];
  assert.ok(planOrderProblems(imagesLate).length > 0, 'images after the apps are reported');
});

// ------------------------------------------------------------------------------------------------ leak check

/** Every file under deploy/aws plus the given extra texts: any long token found here is known, not generated. */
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
  walk(awsDir);
  return texts.join('\n').toLowerCase();
}

/**
 * 20+ character runs of letters/digits that are not known text (same rule as the R3 Azure kit test, copied so importing does not run the
 * Azure cases): not in the kit's files or the inputs, after removing the work folder and repository paths. Lower-case letter-only words are
 * words; a generated password or key has digits or mixed case, so it is reported.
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
  const known = 'secretsmanagerputsecretvalue wrenchwellfakeprefix'.toLowerCase();
  const out = [
    'PLAN: aws SecretsManagerPutSecretValue for wrenchwellfakeprefix',
    'PLAN: read C:\\Users\\someone\\AppData\\Local\\Temp\\ww-r18-awskit-AbC123\\vars-ab12cd.json',
    'PLAN: generate the database password <generated, not shown>',
  ].join('\n');
  assert.deepEqual(unknownLongTokens(out, known, ['C:\\Users\\someone\\AppData\\Local\\Temp\\ww-r18-awskit-AbC123']), []);
  const leaked = `${out}\nPLAN: owner password q8Zr2LmXv0Pt7Wn4Ks1Yb6Hd`;
  assert.deepEqual(unknownLongTokens(leaked, known, []), ['q8Zr2LmXv0Pt7Wn4Ks1Yb6Hd']);
});

// ------------------------------------------------------------------------------------------------ per-shell cases

for (const shell of ['ps1', 'sh']) {
  const name = `install.${shell}`;

  test(`${name} dry run with the example file: exit 0, PLAN steps in order, the final line, no aws/terraform/docker call, no secret leaked`, () => {
    requireKit(shell);
    withWork((work) => {
      const r = run(shell, work, { vars: example, dryRun: true, nonInteractive: true });
      assert.equal(r.status, 0, brief(r));
      assert.equal(lastLine(r), FINAL, `the last line is "${FINAL}"\n${brief(r)}`);
      assert.equal(r.toolCalled, false, `the dry run never calls aws, terraform or docker (called: ${r.toolCalls})`);
      const plan = planLines(r);
      assert.ok(plan.length >= 7, `at least 7 PLAN lines (found ${plan.length})\n${brief(r)}`);
      assert.deepEqual(planOrderProblems(plan), [], `PLAN order: infrastructure, secrets and images, apps, bootstrap-managed, migrate, bootstrap-verify\n${plan.join('\n')}`);
      assert.ok(plan.some((l) => l.includes('<generated, not shown>')), 'the generated secrets are shown as <generated, not shown>');
      const known = corpus([FAKE_ACCOUNT, FINAL]);
      const leaks = unknownLongTokens(r.output, known, [work, repo, tmpdir()]);
      assert.deepEqual(leaks, [], 'no unknown long token (a generated secret) in the output');
    });
  });

  const invalidCases = [
    { what: 'name prefix "Ww_!"', edit: (v) => { v.name_prefix = 'Ww_!'; }, names: /name_prefix/ },
    { what: 'public hostname with a space and an empty label', edit: (v) => { v.public_hostname = 'bad host..fake.example.com'; }, names: /public_hostname/ },
    { what: 'api_max_count below api_min_count', edit: (v) => { v.api_min_count = 3; v.api_max_count = 2; }, names: /api_max_count|api_min_count/ },
    { what: 'region "US East 1"', edit: (v) => { v.region = 'US East 1'; }, names: /\bregion\b/ },
  ];
  for (const c of invalidCases) {
    test(`${name} invalid ${c.what}: exit 2, INVALID line naming the variable, no tool call`, () => {
      requireKit(shell);
      withWork((work) => {
        const vars = editedVars(work, c.edit);
        const r = run(shell, work, { vars, dryRun: true, nonInteractive: true });
        assert.equal(r.status, 2, brief(r));
        assert.ok(invalidLines(r).some((l) => c.names.test(l)), `an INVALID line matches ${c.names}\n${brief(r)}`);
        assert.ok(!r.lines.includes(FINAL), 'no DRY RUN complete line');
        assert.equal(r.toolCalled, false, `no tool call (called: ${r.toolCalls})`);
      });
    });
  }

  test(`${name} invalid account id "12345": exit 2, INVALID line naming the account id, no tool call`, () => {
    requireKit(shell);
    withWork((work) => {
      const r = run(shell, work, { vars: example, account: '12345', dryRun: true, nonInteractive: true });
      assert.equal(r.status, 2, brief(r));
      assert.ok(invalidLines(r).some((l) => /account/i.test(l)), `an INVALID line names the account id\n${brief(r)}`);
      assert.equal(r.toolCalled, false, 'no tool call');
    });
  });

  for (const [secretName, value] of [['db_master_password', 'FAKE-planted-pw-r18-Zq7'], ['app_secret', 'FAKE-planted-secret-r18-Kx4'], ['registry_token', 'FAKE-planted-token-r18-Mv2']]) {
    test(`${name} a var file carrying ${secretName}: exit 2, the value is never printed`, () => {
      requireKit(shell);
      withWork((work) => {
        const vars = editedVars(work, (v) => { v[secretName] = value; });
        const r = run(shell, work, { vars, dryRun: true, nonInteractive: true });
        assert.equal(r.status, 2, brief(r));
        assert.ok(invalidLines(r).some((l) => l.includes(secretName)), `an INVALID line names ${secretName}\n${brief(r)}`);
        assert.ok(!r.output.includes(value), 'the planted value is not printed');
        assert.equal(r.toolCalled, false, 'no tool call');
      });
    });
  }

  test(`${name} non-interactive without dry run: exit 3, REFUSED line, no tool call`, () => {
    requireKit(shell);
    withWork((work) => {
      const r = run(shell, work, { vars: example, dryRun: false, nonInteractive: true });
      assert.equal(r.status, 3, brief(r));
      assert.ok(r.lines.some((l) => l.startsWith('REFUSED: ')), `a REFUSED line\n${brief(r)}`);
      assert.ok(!r.lines.includes(FINAL), 'no DRY RUN complete line');
      assert.equal(r.toolCalled, false, `no tool call (called: ${r.toolCalls})`);
    });
  });

  test(`${name} missing var file: exit 2 with an INVALID line`, () => {
    requireKit(shell);
    withWork((work) => {
      const r = run(shell, work, { vars: join(work, 'no-such-vars.json'), dryRun: true, nonInteractive: true });
      assert.equal(r.status, 2, brief(r));
      assert.ok(invalidLines(r).length >= 1, `an INVALID line\n${brief(r)}`);
      assert.equal(r.toolCalled, false, 'no tool call');
    });
  });
}
