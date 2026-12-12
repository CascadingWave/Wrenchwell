#!/usr/bin/env node
// Validation support package builder (Wrenchwell Run 15 R3, REC-43; Functional Spec Pack D R3 section 4.10). Node built-ins only.
// Builds <out>/validation-package-<version>/ from evidence the build already produces:
//   node tools/validation-package/build.mjs --release-record backend/src/Wrenchwell.Api/release-record.json \
//     --entries docs/requirements/entries --trx <TRX file or folder> --known-issues docs/release/known-issues.md --out <dir> \
//     [--workbook docs/traceability/requirements.md] [--install docs/install/README.md]
// Files written: requirements_trace.csv, test_evidence.csv, known_issues.md, release_notes.md, install.md, demonstration.md,
// validation_statement.md and SHA256SUMS ("<sha256>  <file>" for every other file).
// Rules: ids only from the requirement entries (never titles or Given/When/Then text, so no organization or person name
// reaches the package); a scenario with no test gets an explicit "no evidence" row (a warning, exit 0); the package
// carries no claim wording (a scan over the written files fails the build, exit 1, and no SHA256SUMS is written).
// Exit codes: 0 written (warnings allowed), 1 the claim-wording scan failed, 2 usage or input error.
import { readFileSync, writeFileSync, readdirSync, statSync, mkdirSync, rmSync, existsSync } from 'node:fs';
import { basename, dirname, join, resolve } from 'node:path';
import { createHash } from 'node:crypto';
import { fileURLToPath } from 'node:url';
import { expandIds } from '../../scripts/ops/lib/change-ids.mjs'; // OR17: the one shared expansion

const root = resolve(dirname(fileURLToPath(import.meta.url)), '..', '..');

function usage(msg) {
  if (msg) process.stderr.write(`validation-package: ${msg}\n`);
  process.stderr.write('usage: node tools/validation-package/build.mjs --release-record <file> --entries <folder> --trx <file|folder> --known-issues <file> --out <dir> [--workbook <file>] [--install <file>]\n');
  process.exit(2);
}

// ---------- arguments
const opts = {};
const argv = process.argv.slice(2);
for (let i = 0; i < argv.length; i++) {
  const a = argv[i];
  if (a === '-h' || a === '--help') usage();
  const m = a.match(/^--(release-record|entries|trx|known-issues|out|workbook|install)$/);
  if (!m) usage(`unknown argument ${a}`);
  if (i + 1 >= argv.length) usage(`${a} needs a value`);
  opts[m[1]] = argv[++i];
}
for (const k of ['release-record', 'entries', 'trx', 'known-issues', 'out']) if (!opts[k]) usage(`--${k} is required`);
const installPath = opts.install ?? join(root, 'docs', 'install', 'README.md');

const warnings = [];
const warn = (m) => { warnings.push(m); process.stderr.write(`validation-package: WARNING: ${m}\n`); };

function readText(p) {
  const buf = readFileSync(p);
  if (buf.length >= 2 && buf[0] === 0xff && buf[1] === 0xfe) return buf.subarray(2).toString('utf16le');
  const t = buf.toString('utf8');
  return t.charCodeAt(0) === 0xfeff ? t.slice(1) : t;
}

// ---------- release record
let record;
try { record = JSON.parse(readText(opts['release-record'])); } catch (e) { usage(`cannot read the release record ${opts['release-record']}: ${e.message}`); }
const version = String(record.version ?? '').trim();
if (!/^\d+\.\d+\.\d+([-.][0-9A-Za-z.]+)?$/.test(version)) usage('the release record has no usable version');
const build = String(record.build ?? '').trim();
const releasedOn = String(record.released_on ?? '').trim();
const changes = (Array.isArray(record.change_list) ? record.change_list : []).map((c) =>
  typeof c === 'string' ? { id: c, summary: '', risk: '' } : { id: String(c?.id ?? ''), summary: String(c?.summary ?? ''), risk: String(c?.risk ?? '') });
// Run 16 R3 (FX16-9, F1849): grouped change ids expand to their single ids, as the release gate reads them
const changeIds = new Set(changes.flatMap((c) => expandIds(c.id)));

// ---------- requirement entries (ids and scenario ids only)
if (!existsSync(opts.entries) || !statSync(opts.entries).isDirectory()) usage(`--entries ${opts.entries} is not a folder`);
const entries = readdirSync(opts.entries).filter((f) => f.endsWith('.md')).sort().map((f) => {
  const text = readText(join(opts.entries, f));
  const fm = text.match(/^---\r?\n([\s\S]*?)\r?\n---/)?.[1] ?? '';
  const id = (fm.match(/^id:\s*"?([A-Z]{2,6}-\d{1,4})"?\s*$/m) || [])[1] ?? '';
  const scenarios = [];
  for (const m of text.matchAll(/^###\s+([A-Z]{2,6}-\d{1,4})-((?:AC|S)\d+):/gm)) if (!id || m[1] === id) scenarios.push(`${m[1]}-${m[2]}`);
  return { id, scenarios: [...new Set(scenarios)] };
}).filter((e) => e.id);
// the release's own requirements: the entries the change list names (all entries when it names none of them)
let inScope = entries.filter((e) => changeIds.has(e.id));
if (inScope.length === 0) { warn('the change list names no requirement entry; every entry is traced'); inScope = entries; }
for (const id of changeIds) {
  if (/^(REC|FDA)-/.test(id) && !entries.some((e) => e.id === id)) warn(`change item ${id} has no requirement entry in ${opts.entries}`);
}

// ---------- TRX results
function trxFiles(p) {
  if (!existsSync(p)) usage(`--trx ${p} does not exist`);
  if (statSync(p).isFile()) return [p];
  const acc = [];
  const walk = (d) => { for (const n of readdirSync(d).sort()) { const q = join(d, n); if (statSync(q).isDirectory()) walk(q); else if (n.toLowerCase().endsWith('.trx')) acc.push(q); } };
  walk(p);
  return acc;
}
const unxml = (s) => s.replace(/&lt;/g, '<').replace(/&gt;/g, '>').replace(/&quot;/g, '"').replace(/&apos;/g, "'").replace(/&#(\d+);/g, (_, n) => String.fromCharCode(+n)).replace(/&amp;/g, '&');
const attrs = (tag) => { const o = {}; for (const m of tag.matchAll(/([A-Za-z_:][\w:.-]*)\s*=\s*"([^"]*)"/g)) o[m[1]] = unxml(m[2]); return o; };
const results = [];
const files = trxFiles(opts.trx);
if (files.length === 0) warn(`no .trx file under ${opts.trx}`);
for (const f of files) {
  const text = readText(f);
  const run = attrs(text.match(/<TestRun\b[^>]*>/)?.[0] ?? '');
  for (const m of text.matchAll(/<UnitTestResult\b[^>]*>/g)) {
    const r = attrs(m[0]);
    results.push({ testName: r.testName ?? '', outcome: r.outcome ?? '', start: r.startTime ?? '', end: r.endTime ?? '', runId: run.id ?? '', runName: run.name ?? '', computer: r.computerName ?? '' });
  }
}

// ---------- trace: REC-31-AC1 is traced by a test name containing "REC31_AC1_"
const token = (scenario) => { const m = scenario.match(/^([A-Z]+)-(\d+)-((?:AC|S)\d+)$/); return m ? `${m[1]}${m[2]}_${m[3]}_` : null; };
const csv = (v) => { const s = String(v ?? ''); return /[",\r\n]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s; };
const trace = [['requirement_id', 'scenario_id', 'test_name', 'result', 'test_run_id', 'build_version', 'evidence']];
let traced = 0, missing = 0;
for (const e of inScope) {
  if (e.scenarios.length === 0) { trace.push([e.id, '', '', '', '', version, 'no evidence']); missing++; warn(`${e.id} has no acceptance scenario headings`); continue; }
  for (const s of e.scenarios) {
    const t = token(s);
    const hits = t ? results.filter((r) => r.testName.includes(t)) : [];
    if (hits.length === 0) { trace.push([e.id, s, '', '', '', version, 'no evidence']); missing++; warn(`${s}: no test`); continue; }
    for (const h of hits) { trace.push([e.id, s, h.testName, h.outcome, h.runId, version, 'traced']); traced++; }
  }
}
const evidence = [['test_name', 'outcome', 'start', 'end', 'test_run_id', 'test_run_name', 'computer_name']];
for (const r of results) evidence.push([r.testName, r.outcome, r.start, r.end, r.runId, r.runName, r.computer]);

// ---------- documents
const releaseNotes = [
  `# Release notes, Wrenchwell ${version}`, '',
  `- Version: ${version}`, `- Build: ${build || '(not recorded)'}`, `- Released on: ${releasedOn || '(not recorded)'}`, '',
  '## Changes', '',
  '| Id | Summary | Risk |', '|---|---|---|',
  ...changes.map((c) => `| ${c.id} | ${c.summary.replace(/\|/g, '/')} | ${c.risk.replace(/\|/g, '/')} |`), '',
  `Trace: ${traced} traced row(s), ${missing} scenario(s) with no evidence (see requirements_trace.csv).`,
];
if (opts.workbook) {
  if (existsSync(opts.workbook)) releaseNotes.push('', `Requirement workbook used: ${basename(opts.workbook)}, SHA-256 ${createHash('sha256').update(readFileSync(opts.workbook)).digest('hex')}.`);
  else warn(`--workbook ${opts.workbook} does not exist`);
}
const installText = existsSync(installPath) ? readText(installPath)
  : (warn(`install document ${installPath} not found; a pointer is written`), '# Installation\n\nThe installation guide ships with the release as docs/install/README.md.\n');
const demonstration = [
  '# Demonstration: detecting an altered signed record', '',
  'Run these steps on a scratch organization of a test installation, never on production data.', '',
  '1. Create a record of a signed record type, sign it, and note the record id.',
  '2. Verify the signatures: as a user with audit.view, `POST /api/v1/audit/verify-signatures`. Every signature reports verified.',
  '3. Export the single record (the single-record export) and run its verify: `verify.json` and `signatures.csv` list `live_result` verified for each signature.',
  '4. On the test installation only, change the stored signed content of that record directly in the database (the step an attacker would take).',
  '5. Repeat step 2: the altered signature reports a mismatch (`stored_content_altered` or `changed_after_signing`) by id.',
  '6. Repeat the single-record export verify: `live_result` for the altered signature is no longer verified.',
  '7. Run `Wrenchwell.Tools audit-verify --signatures` against the test database: it exits 1 and prints the first mismatch (record, signer, signing time).',
  '8. Discard the scratch organization and its database.', '',
].join('\n');
const statement = [
  '# Validation statement', '',
  "Validation of this system is the customer's responsibility. The validation support package is not a validation.", '',
  "AI features are off by default; enabling an AI feature needs the customer's own validation of that feature.", '',
].join('\n');

// ---------- write
const pkg = join(resolve(opts.out), `validation-package-${version}`);
rmSync(pkg, { recursive: true, force: true });
mkdirSync(pkg, { recursive: true });
const lf = (s) => s.replace(/\r\n/g, '\n');
const out = {
  'requirements_trace.csv': trace.map((r) => r.map(csv).join(',')).join('\n') + '\n',
  'test_evidence.csv': evidence.map((r) => r.map(csv).join(',')).join('\n') + '\n',
  'known_issues.md': lf(readText(opts['known-issues'])),
  'release_notes.md': releaseNotes.join('\n') + '\n',
  'install.md': lf(installText),
  'demonstration.md': demonstration,
  'validation_statement.md': statement,
};
for (const [name, text] of Object.entries(out)) writeFileSync(join(pkg, name), text, 'utf8');

// claim-wording scan over everything written (fail closed: no SHA256SUMS)
const claim = /\bcompliant\b|\bcertified\b|\baudit[\s-]+ready\b/i;
const bad = Object.entries(out).filter(([, t]) => claim.test(t)).map(([n]) => n);
if (bad.length) {
  process.stderr.write(`validation-package: claim wording found in ${bad.join(', ')}; remove it from the input and rebuild (no SHA256SUMS written)\n`);
  process.exit(1);
}
const sums = Object.keys(out).sort().map((n) => `${createHash('sha256').update(readFileSync(join(pkg, n))).digest('hex')}  ${n}`).join('\n') + '\n';
writeFileSync(join(pkg, 'SHA256SUMS'), sums, 'utf8');
process.stdout.write(`validation-package: wrote ${pkg} (${traced} traced, ${missing} no evidence, ${results.length} test result(s), ${warnings.length} warning(s))\n`);
process.exit(0);
