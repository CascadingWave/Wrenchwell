// Step 6 of scripts/ops/release-gate.sh (Run 15 R3, REC-43-AC3): the validation package check. Node built-ins only.
//   node validation-package-check.mjs <release record json> [<package dir>]
// Exit 0: the release names no REC- or FDA- item (prints "not required"), or the package folder holds a SHA256SUMS that
// lists requirements_trace.csv and verifies, and every row of requirements_trace.csv has build_version equal to the
// release version (prints "verified"). Exit 1: blocked; the reason is printed on one line (the gate prefixes it with
// "Validation package missing or not for this release"). Exit 2: the release record cannot be read (fail closed).
import { readFileSync, existsSync, statSync, readdirSync } from 'node:fs';
import { createHash } from 'node:crypto';
import { join, relative, resolve, sep } from 'node:path';
import { expandIds } from './change-ids.mjs'; // OR17: the one shared expansion

const [recordFile, packageDir] = process.argv.slice(2);
const blocked = (m) => { process.stdout.write(`${m}\n`); process.exit(1); };
let record;
try { record = JSON.parse(readFileSync(recordFile, 'utf8').replace(/^﻿/, '')); } catch (e) {
  process.stderr.write(`release-gate: TOOL ERROR: release record ${recordFile} cannot be read (${e.message}); the release is not cleared\n`);
  process.exit(2);
}
const version = String(record.version ?? '').trim();
const ids = (Array.isArray(record.change_list) ? record.change_list : []).flatMap((c) => expandIds(typeof c === 'string' ? c : String(c?.id ?? '')));
if (!ids.some((id) => /^(REC|FDA)-/.test(id))) { process.stdout.write(`not required: release ${version || '(no version)'} names no REC or FDA item\n`); process.exit(0); }
if (!version) blocked('the release record has no version');
if (!packageDir) blocked(`release ${version} names REC/FDA items; pass --package-dir <validation-package-${version} folder>`);
if (!existsSync(packageDir) || !statSync(packageDir).isDirectory()) blocked(`${packageDir} is not a folder`);
const sumsFile = join(packageDir, 'SHA256SUMS');
if (!existsSync(sumsFile)) blocked(`no SHA256SUMS in ${packageDir}`);

// SHA256SUMS: "<64 hex>  <name>" (or " *<name>"); every line must parse and verify, and requirements_trace.csv must be listed
const base = resolve(packageDir);
const lines = readFileSync(sumsFile, 'utf8').split(/\r?\n/).filter((l) => l.trim() !== '');
if (lines.length === 0) blocked('SHA256SUMS is empty');
const listed = new Set();
for (const line of lines) {
  const m = line.match(/^([0-9a-f]{64}) [ *](.+)$/);
  if (!m) blocked(`SHA256SUMS has a line that is not "<sha256>  <file>": ${line.slice(0, 80)}`);
  const target = resolve(base, m[2]);
  if (!target.startsWith(base + sep)) blocked(`SHA256SUMS names a file outside the package: ${m[2]}`);
  if (!existsSync(target)) blocked(`SHA256SUMS does not verify: ${m[2]} is missing`);
  if (createHash('sha256').update(readFileSync(target)).digest('hex') !== m[1]) blocked(`SHA256SUMS does not verify: ${m[2]} changed`);
  listed.add(m[2]);
}
if (!listed.has('requirements_trace.csv')) blocked('SHA256SUMS does not list requirements_trace.csv');

// requirements_trace.csv: RFC 4180 fields; the build_version column of every data row equals the release version
const text = readFileSync(join(packageDir, 'requirements_trace.csv'), 'utf8').replace(/^﻿/, '');
const rows = [];
let row = [], field = '', quoted = false;
for (let i = 0; i < text.length; i++) {
  const c = text[i];
  if (quoted) {
    if (c === '"') { if (text[i + 1] === '"') { field += '"'; i++; } else quoted = false; } else field += c;
  } else if (c === '"') quoted = true;
  else if (c === ',') { row.push(field); field = ''; }
  else if (c === '\n') { row.push(field.replace(/\r$/, '')); rows.push(row); row = []; field = ''; }
  else field += c;
}
if (field !== '' || row.length) { row.push(field.replace(/\r$/, '')); rows.push(row); }
const k = (rows[0] ?? []).indexOf('build_version');
if (k < 0) blocked('requirements_trace.csv has no build_version column');
const data = rows.slice(1).filter((r) => r.some((x) => x !== ''));
if (data.length === 0) blocked('requirements_trace.csv has no rows');
const versions = [...new Set(data.map((r) => r[k] ?? ''))];
if (versions.length !== 1 || versions[0] !== version) blocked(`requirements_trace.csv is for build version ${versions.join(' ')}, not ${version}`);
// Run 16 R3 (FX16-9, C2): the package must trace this release. A trace where every row is "no evidence" is refused; then each REC/FDA
// id of the change list needs at least one traced row; then every file of the package folder (recursive, except SHA256SUMS) must be listed
const rid = (rows[0] ?? []).indexOf('requirement_id');
const ev = (rows[0] ?? []).indexOf('evidence');
if (rid < 0 || ev < 0) blocked('requirements_trace.csv has no requirement_id or evidence column');
if (!data.some((r) => (r[ev] ?? '') === 'traced')) blocked('requirements_trace.csv has no traced row');
for (const id of ids.filter((x) => /^(REC|FDA)-/.test(x))) {
  if (!data.some((r) => r[rid] === id && r[ev] === 'traced')) blocked(`no traced row for ${id}`);
}
const walkFiles = (d) => readdirSync(d, { withFileTypes: true }).flatMap((e) => (e.isDirectory() ? walkFiles(join(d, e.name)) : [join(d, e.name)]));
for (const file of walkFiles(base)) {
  const rel = relative(base, file).split(sep).join('/');
  if (rel === 'SHA256SUMS') continue;
  if (!listed.has(rel)) blocked(`SHA256SUMS does not cover ${rel}`);
}
process.stdout.write(`verified: validation package for ${version} (${data.length} trace rows, ${listed.size} files in SHA256SUMS)\n`);
process.exit(0);
