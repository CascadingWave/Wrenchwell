// Run 18 Gate 4 scope 0 (head e99f2c02), node layer. QA red first, tests only.
//   node --test scripts/ops/tests/scope0-r18.test.mjs
// node:test + node:assert, Node built-ins only. NO network, NO cloud: a FAKE `aws` (sh script for bash, aws.cmd for PowerShell) is first on
// PATH; its answer to get-secret-value is chosen by FAKE_AWS_MODE (ok | notfound | denied) and every call is appended to a marker file.
// Item 2 (deploy/aws/install.sh and install.ps1, rerun secret check): the dry run never reaches the secret loop, so this test EXTRACTS the
// real code and runs only that: every function the script defines, then stubs (out / new_password / fail, Get-RandomPassword) and FAKE
// inputs, then the script's own `for` / `foreach` block that puts the database passwords (the block holding put-secret-value). Expected:
//   ok        -> exit 0, nothing put (a stored password is kept)
//   notfound  -> exit 0, a password put for each secret (ResourceNotFoundException = no value yet)
//   denied    -> exit != 0, the output names the secret, NOTHING put, the generated value never printed   (RED today: it overwrites)
// Item 4 (optional executable part): what a native exe receives from Windows PowerShell 5.1 (and pwsh 7, when installed) for the two -target
// literal forms; it documents the premise of the structural S4 test (Run18Gate4Scope0Tests). pwsh is not installed on this machine: skipped.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync, writeFileSync, mkdirSync, mkdtempSync, rmSync, existsSync, chmodSync } from 'node:fs';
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
const FAKE_PW = 'FAKEPWVALUE0123456789abcdefghijk';
const NAMES = ['ww-owner-password', 'ww-app-password'];

// ------------------------------------------------------------------------------------------------ extraction

const lines = (text) => text.replace(/\r/g, '').split('\n');

/** [start, end] of a brace block starting at line i (brace counting; ${...} balances itself). */
function braceEnd(ls, i) {
  let depth = 0; let opened = false;
  for (let j = i; j < ls.length; j++) {
    for (const ch of ls[j]) { if (ch === '{') { depth++; opened = true; } else if (ch === '}') depth--; }
    if (opened && depth <= 0) return j;
  }
  return ls.length - 1;
}

/** sh: every function definition, and the for-loop block holding put-secret-value. */
export function extractSh(script) {
  const ls = lines(script);
  const fns = [];
  for (let i = 0; i < ls.length; i++) {
    if (/^\s*[A-Za-z_][\w-]*\s*\(\)\s*\{/.test(ls[i])) { const e = braceEnd(ls, i); fns.push(ls.slice(i, e + 1).join('\n')); i = e; }
  }
  for (let i = 0; i < ls.length; i++) {
    if (!/^\s*for\s+\w+\s+in\b.*;\s*do\b/.test(ls[i])) continue;
    let depth = 0; let end = -1;
    for (let j = i; j < ls.length; j++) {
      const code = ls[j].replace(/#.*$/, '');
      depth += (code.match(/(^|[\s;])do(\s|$)/g) ?? []).length;
      depth -= (code.match(/(^|[\s;])done(\s|;|$)/g) ?? []).length;
      if (depth <= 0) { end = j; break; }
    }
    const block = ls.slice(i, end + 1).join('\n');
    if (end > 0 && block.includes('put-secret-value')) return { fns, loop: block };
  }
  return { fns, loop: null };
}

/** ps1: every function definition, the ErrorActionPreference line, and the foreach block holding put-secret-value. */
export function extractPs1(script) {
  const ls = lines(script);
  const fns = [];
  for (let i = 0; i < ls.length; i++) {
    if (/^\s*function\s+[\w-]+/.test(ls[i])) { const e = braceEnd(ls, i); fns.push(ls.slice(i, e + 1).join('\n')); i = e; }
  }
  const prefs = ls.filter((l) => /^\s*(\$ErrorActionPreference\s*=|Set-StrictMode\b)/.test(l));
  for (let i = 0; i < ls.length; i++) {
    if (!/^\s*foreach\s*\(\s*\$\w+\s+in\b/.test(ls[i])) continue;
    const e = braceEnd(ls, i);
    const block = ls.slice(i, e + 1).join('\n');
    if (block.includes('put-secret-value')) return { fns, prefs, loop: block };
  }
  return { fns, prefs, loop: null };
}

// ------------------------------------------------------------------------------------------------ fake aws

function fakeAws(work) {
  const bin = join(work, 'fakebin');
  mkdirSync(bin, { recursive: true });
  const marker = join(work, 'aws-calls.txt');
  writeFileSync(join(bin, 'aws'), [
    '#!/bin/sh',
    'echo "aws $*" >> "$MARKER"',
    'case "$*" in *put-secret-value*) echo v1; exit 0 ;; esac',
    'case "$FAKE_AWS_MODE" in',
    '  ok) echo fake-version-id; exit 0 ;;',
    '  notfound) echo "An error occurred (ResourceNotFoundException) when calling the GetSecretValue operation: Secrets Manager can\'t find the specified secret value for staging label: AWSCURRENT" >&2; exit 254 ;;',
    '  *) echo "An error occurred (AccessDeniedException) when calling the GetSecretValue operation: User: arn:aws:sts::000000000000:assumed-role/fake is not authorized" >&2; exit 254 ;;',
    'esac',
    '',
  ].join('\n'));
  chmodSync(join(bin, 'aws'), 0o755);
  writeFileSync(join(bin, 'aws.cmd'), [
    '@echo off',
    'echo aws %*>>"%MARKER%"',
    'echo %* | findstr /c:"put-secret-value" >nul && (echo v1& exit /b 0)',
    'if "%FAKE_AWS_MODE%"=="ok" goto ok',
    'if "%FAKE_AWS_MODE%"=="notfound" goto nf',
    '>&2 echo An error occurred ^(AccessDeniedException^) when calling the GetSecretValue operation: not authorized',
    'exit /b 254',
    ':ok',
    'echo fake-version-id',
    'exit /b 0',
    ':nf',
    '>&2 echo An error occurred ^(ResourceNotFoundException^) when calling the GetSecretValue operation: Secrets Manager can\'t find the specified secret value for staging label: AWSCURRENT',
    'exit /b 254',
    '',
  ].join('\r\n'));
  return { bin, marker };
}

function withWork(fn) {
  const work = mkdtempSync(join(tmpdir(), 'ww-r18-scope0-'));
  try { return fn(work); } finally { rmSync(work, { recursive: true, force: true }); }
}

function calls(marker) {
  return existsSync(marker) ? readFileSync(marker, 'utf8').split(/\r?\n/).filter((l) => l.trim().length > 0) : [];
}

function runSh(mode) {
  const { fns, loop } = extractSh(readFileSync(join(repo, 'deploy', 'aws', 'install.sh'), 'utf8'));
  assert.ok(loop, 'install.sh: the for-loop that puts the database passwords (put-secret-value) was not found');
  return withWork((work) => {
    const { bin, marker } = fakeAws(work);
    const tmp = join(work, 'tmp').replace(/\\/g, '/');
    mkdirSync(tmp);
    const harness = [
      'set -euo pipefail',
      ...fns,
      // stubs AFTER the script's functions (they replace out / new_password / fail / confirm_yes)
      'out() { printf \'arn:fake:secret:%s\' "${2:-$1}"; }',
      `new_password() { printf '${FAKE_PW}'; }`,
      'fail() { echo "FAILED: $1"; exit 1; }',
      'confirm_yes() { :; }',
      `REGION=us-east-1; MODE=rds; PREFIX=wwfake; TMP='${tmp}'; NAMES='${NAMES.join(' ')}'`,
      loop,
      'echo HARNESS-DONE',
      '',
    ].join('\n');
    const file = join(work, 'harness.sh');
    writeFileSync(file, harness);
    const r = spawnSync(bashExe, [file.replace(/\\/g, '/')], {
      encoding: 'utf8', timeout: 60000,
      env: { ...process.env, FAKE_AWS_MODE: mode, MARKER: marker.replace(/\\/g, '/'), PATH: `${bin}${delimiter}${process.env.PATH}` },
    });
    return { status: r.status, out: `${r.stdout ?? ''}${r.stderr ?? ''}`, calls: calls(marker) };
  });
}

function runPs1(mode) {
  const { fns, prefs, loop } = extractPs1(readFileSync(join(repo, 'deploy', 'aws', 'install.ps1'), 'utf8'));
  assert.ok(loop, 'install.ps1: the foreach that puts the database passwords (put-secret-value) was not found');
  return withWork((work) => {
    const { bin, marker } = fakeAws(work);
    const tmp = join(work, 'tmp');
    mkdirSync(tmp);
    const harness = [
      ...(prefs.length > 0 ? prefs : ["$ErrorActionPreference = 'Stop'"]),
      ...fns,
      `function Get-RandomPassword { '${FAKE_PW}' }`,
      `$region = 'us-east-1'; $mode = 'rds'; $prefix = 'wwfake'; $tmp = '${tmp}'`,
      `$names = @(${NAMES.map((n) => `'${n}'`).join(', ')})`,
      `$out = [pscustomobject]@{ secret_ids = [pscustomobject]@{ value = [pscustomobject]@{ ${NAMES.map((n) => `'${n}' = 'arn:fake:secret:${n}'`).join('; ')} } } }`,
      'try {',
      loop,
      "    Write-Output 'HARNESS-DONE'",
      '    exit 0',
      '}',
      'catch { Write-Output "FAILED: $($_.Exception.Message)"; exit 1 }',
      '',
    ].join('\r\n');
    const file = join(work, 'harness.ps1');
    writeFileSync(file, harness);
    const r = spawnSync(psExe, ['-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', file], {
      encoding: 'utf8', timeout: 120000,
      env: { ...process.env, FAKE_AWS_MODE: mode, MARKER: marker, PATH: `${bin}${delimiter}${process.env.PATH}` },
    });
    return { status: r.status, out: `${r.stdout ?? ''}${r.stderr ?? ''}`, calls: calls(marker) };
  });
}

const RUNNERS = { sh: runSh, ps1: runPs1 };

// ------------------------------------------------------------------------------------------------ item 2

test('item 2 control: the extractors find a planted loop and functions', () => {
  const sh = extractSh('f() {\n  echo x\n}\nfor n in $NAMES; do\n  if true; then echo y; fi\n  aws secretsmanager put-secret-value x\ndone\necho after\n');
  assert.equal(sh.fns.length, 1);
  assert.ok(sh.loop.endsWith('done') && sh.loop.includes('put-secret-value') && !sh.loop.includes('after'), sh.loop);
  const ps = extractPs1("$ErrorActionPreference = 'Stop'\nfunction G { 'x' }\nforeach ($n in $names) {\n    if ($a) { 1 }\n    Invoke-Checked aws @('secretsmanager', 'put-secret-value')\n}\nWrite-Output after\n");
  assert.equal(ps.fns.length, 1);
  assert.equal(ps.prefs.length, 1);
  assert.ok(ps.loop.trim().endsWith('}') && !ps.loop.includes('after'), ps.loop);
});

for (const shell of ['sh', 'ps1']) {
  test(`item 2 ${shell}: a stored password (get-secret-value ok) is kept: exit 0, nothing put`, () => {
    const r = RUNNERS[shell]('ok');
    assert.equal(r.status, 0, r.out);
    assert.ok(r.out.includes('HARNESS-DONE'), r.out);
    assert.deepEqual(r.calls.filter((c) => c.includes('put-secret-value')), [], r.calls.join('\n'));
  });

  test(`item 2 ${shell}: ResourceNotFoundException (no value yet) generates and puts each password`, () => {
    const r = RUNNERS[shell]('notfound');
    assert.equal(r.status, 0, r.out);
    const puts = r.calls.filter((c) => c.includes('put-secret-value'));
    for (const n of NAMES) assert.ok(puts.some((c) => c.includes(n)), `a password is put for ${n}: ${r.calls.join(' | ')}`);
    assert.ok(!r.out.includes(FAKE_PW), 'the generated value is never printed');
  });

  test(`item 2 ${shell}: any OTHER get-secret-value error (AccessDenied) stops the script naming the secret, nothing put, no value printed`, () => {
    const r = RUNNERS[shell]('denied');
    const puts = r.calls.filter((c) => c.includes('put-secret-value'));
    assert.deepEqual(puts, [], `no password is generated over a secret that could not be read: ${puts.join(' | ')}`);
    assert.notEqual(r.status, 0, `the script stops: ${r.out}`);
    assert.ok(r.out.includes(NAMES[0]), `the failure names the secret ${NAMES[0]}: ${r.out}`);
    assert.ok(!r.out.includes(FAKE_PW), 'no value is printed');
  });
}

// ------------------------------------------------------------------------------------------------ item 4 (optional, premise of S4)

function argvVia(shellExe, literal) {
  return withWork((work) => {
    const probe = join(work, 'argv-probe.ps1');
    writeFileSync(probe, `& node -e "process.stdout.write(process.argv[1])" -- ${literal}
`);
    const r = spawnSync(shellExe, ['-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', probe], { encoding: 'utf8', timeout: 60000 });
    return (r.stdout ?? '').trim();
  });
}

const WANT = '-target=aws_ecs_task_definition.app["tools"]';
const ESCAPED = "'-target=aws_ecs_task_definition.app[\\\"tools\\\"]'";
const PLAIN = "'-target=aws_ecs_task_definition.app[\"tools\"]'";

test('item 4 (premise): Windows PowerShell 5.1 delivers the escaped [\\"tools\\"] form as ["tools"]; the plain form loses its quotes', { skip: !isWin }, () => {
  assert.equal(argvVia('powershell.exe', ESCAPED), WANT);
  assert.notEqual(argvVia('powershell.exe', PLAIN), WANT);
});

const hasPwsh = spawnSync('pwsh', ['-NoProfile', '-Command', '$PSVersionTable.PSVersion.ToString()'], { encoding: 'utf8' }).status === 0;
test('item 4 (premise): PowerShell 7.3+ (Standard passing) delivers the plain form as ["tools"]', { skip: hasPwsh ? false : 'pwsh is not installed' }, () => {
  assert.equal(argvVia('pwsh', PLAIN), WANT);
});
