// Release gate of scripts/ops/release-scan.sh (PLT-25 AC2; R6g items 6 and 7, decision D87).
//   node release-gate.mjs <dotnet_vuln.txt> <npm_audit.json> <exceptions file> <levels, e.g. High|Critical> <solution .sln> [<mobile npm_audit.json>]
// Prints the npm summary on the first line ("NPM <json>"), with a mobile audit the mobile summary next ("NPM_MOBILE <json>"), then the
// markdown of the release-gate section. Run 17 R4 (S17-2): the mobile audit (optional argument) meets the same threshold and exceptions.
// Exit 0: nothing at or above the threshold without a valid exception. Exit 1: blocked.
// Exit 2: a scan result is missing or unreadable (fail closed: a scan that did not run never passes).
// Exceptions: one line per accepted finding, "<package or advisory id> | <owner> | <reason> | <expiry yyyy-mm-dd>".
// A line applies only when owner and reason are filled and the expiry is a real date not in the past (UTC). The first
// field is compared as a whole, case-insensitively, with the package name or an advisory id (GHSA or CVE); a finding
// with several advisories is excused by its package name or by exceptions for every one of its advisories.
// .NET parsing (R6h CR1, decision D88): a package row starts with ">"; its second and later advisories are printed on
// continuation lines (severity and advisory URL only) and are attached to the package of the preceding ">" row. Fail
// closed (exit 2) when a line carrying a severity word (Low, Moderate, High, Critical) is not understood, when a project
// of the solution has no per-project result line, or when the output reports a missing assets file (no restore).
import { readFileSync, existsSync } from 'node:fs';

const [dotnetFile, npmFile, exceptionsFile, levels, solutionFile, mobileNpmFile] = process.argv.slice(2);
const toolError = (message) => {
  console.error(`release-scan: TOOL ERROR: ${message}. The release is not cleared; fix the scan and run it again.`);
  process.exit(2);
};
const severityMatches = (s) => levels.split('|').some((l) => l.toLowerCase() === String(s ?? '').toLowerCase());
const advisoryId = (text) => {
  const m = /\b(GHSA(?:-[0-9a-z]{4}){3}|CVE-\d{4}-\d{4,})\b/i.exec(String(text ?? ''));
  return m ? m[1].toUpperCase() : null;
};

// ---- .NET: dotnet list package --vulnerable --include-transitive
if (!existsSync(dotnetFile)) toolError('the .NET vulnerability scan produced no output');
const dotnetText = readFileSync(dotnetFile, 'utf8');
if (/^\s*error\b/im.test(dotnetText)) toolError('the .NET vulnerability scan reported an error');
if (/No assets file/i.test(dotnetText)) toolError('the .NET vulnerability scan reported a missing assets file (run restore)');
// every project of the solution must have its own result line
if (!solutionFile || !existsSync(solutionFile)) toolError('the solution file was not given or does not exist');
const projects = [...readFileSync(solutionFile, 'utf8').matchAll(/^Project\("[^"]*"\)\s*=\s*"[^"]*",\s*"([^"]+\.csproj)"/gm)]
  .map((m) => m[1].split(/[\\/]/).pop().replace(/\.csproj$/i, ''));
if (projects.length === 0) toolError('no projects were found in the solution file');
const resultLine = /^\s*(?:The given project|Project) `([^`]+)` (?:has no vulnerable packages|has the following vulnerable packages)/;
const reported = new Set();
for (const line of dotnetText.split(/\r?\n/)) {
  const m = resultLine.exec(line);
  if (m) reported.add(m[1].toLowerCase());
}
const missing = projects.filter((p) => !reported.has(p.toLowerCase()));
if (missing.length) toolError(`the .NET vulnerability scan output has no per-project result for ${missing.join(', ')}`);
const severityWord = /\b(Low|Moderate|High|Critical)\b/;
const packages = [];
let current = null;
for (const line of dotnetText.split(/\r?\n/)) {
  if (resultLine.test(line)) { current = null; continue; }
  const row = /^\s*>\s+(\S+)\s+(.*)$/.exec(line);
  if (row) {
    const tokens = row[2].trim().split(/\s+/);
    const at = tokens.findIndex((t) => /^(Low|Moderate|High|Critical)$/i.test(t));
    if (at < 0 || at !== tokens.length - 2) toolError(`unrecognised package row in the .NET vulnerability scan: "${line.trim()}"`);
    current = { name: row[1], advisories: [{ severity: tokens[at], url: tokens[at + 1] }] };
    packages.push(current);
    continue;
  }
  const cont = /^\s+(Low|Moderate|High|Critical)\s+(\S+)\s*$/i.exec(line);
  if (cont) {
    if (!current) toolError(`advisory line without a package row in the .NET vulnerability scan: "${line.trim()}"`);
    current.advisories.push({ severity: cont[1], url: cont[2] });
    continue;
  }
  if (!line.trim()) continue; // a blank line ends nothing: the next row or header follows
  if (/^\s*(Top-level|Transitive) Package\b/.test(line)) { current = null; continue; }
  if (severityWord.test(line)) toolError(`a line with a severity in the .NET vulnerability scan was not understood: "${line.trim()}"`);
}
const findings = [];
for (const p of packages) {
  const hits = p.advisories.filter((a) => severityMatches(a.severity));
  if (!hits.length) continue;
  // an advisory without a GHSA/CVE id leaves the finding excusable by its package name only
  const found = hits.map((a) => advisoryId(a.url));
  const ids = found.every(Boolean) ? [...new Set(found)] : [];
  findings.push({ source: '.NET', name: p.name, severity: [...new Set(hits.map((a) => a.severity))].join('/'), ids });
}

// ---- npm: npm audit --omit=dev --json (exits 1 when it finds something, so the JSON decides, not the exit code)
// Run 17 R4 (S17-2): the same reading for the frontend audit and, when given, the mobile audit (fail closed on either)
const readAudit = (file, label, source) => {
  let audit;
  try {
    audit = JSON.parse(existsSync(file) ? readFileSync(file, 'utf8') : '');
  } catch {
    toolError(`npm audit${label} did not produce a JSON report`);
  }
  if (audit === null || typeof audit !== 'object' || Array.isArray(audit)) toolError(`npm audit${label} did not produce a JSON report`);
  if (audit.error) toolError(`npm audit${label} failed (${audit.error.code ?? 'error'}: ${audit.error.summary ?? 'no summary'})`);
  const summary = audit.metadata?.vulnerabilities;
  if (!summary || typeof summary !== 'object' || !audit.vulnerabilities || typeof audit.vulnerabilities !== 'object') {
    toolError(`npm audit${label} report has no vulnerabilities section`);
  }
  for (const [name, v] of Object.entries(audit.vulnerabilities)) {
    if (!severityMatches(v?.severity)) continue;
    const ids = new Set();
    for (const via of Array.isArray(v.via) ? v.via : []) {
      if (via && typeof via === 'object') {
        for (const text of [via.url, ...(Array.isArray(via.cve) ? via.cve : [])]) {
          const id = advisoryId(text);
          if (id) ids.add(id);
        }
      }
    }
    findings.push({ source, name, severity: v.severity, ids: [...ids] });
  }
  return summary;
};
const summary = readAudit(npmFile, '', 'npm');
const mobileSummary = mobileNpmFile ? readAudit(mobileNpmFile, ' (mobile)', 'npm (mobile)') : null;

// ---- exceptions
const today = new Date().toISOString().slice(0, 10);
const valid = [];
const notApplied = [];
const lines = exceptionsFile && existsSync(exceptionsFile) ? readFileSync(exceptionsFile, 'utf8').split(/\r?\n/) : [];
for (const raw of lines) {
  const line = raw.trim();
  if (!line || line.startsWith('#')) continue;
  const f = line.split('|').map((x) => x.trim());
  const realDate = f.length === 4 && /^\d{4}-\d{2}-\d{2}$/.test(f[3]) && new Date(`${f[3]}T00:00:00Z`).toISOString().slice(0, 10) === f[3];
  let why = null;
  if (f.length !== 4) why = 'needs four fields: id | owner | reason | expiry';
  else if (!f[0]) why = 'no package or advisory id';
  else if (!f[1]) why = 'no owner';
  else if (!f[2]) why = 'no reason';
  else if (!realDate) why = 'expiry is not a yyyy-mm-dd date';
  else if (f[3] < today) why = `expired on ${f[3]}`;
  if (why) notApplied.push(`${line}  (${why})`);
  else valid.push({ id: f[0].toLowerCase(), line });
}
const excusedBy = (finding) => {
  const byName = valid.find((e) => e.id === finding.name.toLowerCase());
  if (byName) return [byName.line];
  if (finding.ids.length === 0) return null;
  const byIds = finding.ids.map((id) => valid.find((e) => e.id === id.toLowerCase()));
  return byIds.every(Boolean) ? byIds.map((e) => e.line) : null;
};

const blocked = [];
const excused = [];
for (const f of findings) {
  const text = `${f.source} ${f.name} ${f.severity}${f.ids.length ? ` (${f.ids.join(', ')})` : ''}`;
  const by = excusedBy(f);
  if (by) excused.push(`${text}  excused by: ${by.join('; ')}`);
  else blocked.push(text);
}

console.log(`NPM ${JSON.stringify(summary)}`);
if (mobileSummary) console.log(`NPM_MOBILE ${JSON.stringify(mobileSummary)}`);
if (blocked.length) {
  console.log('BLOCKED by findings without a valid recorded exception:');
  console.log('```');
  blocked.forEach((b) => console.log(b));
  console.log('```');
} else {
  console.log('PASS: no finding at or above the threshold without a valid recorded exception.');
}
if (excused.length) {
  console.log('\nExcused by a recorded exception:');
  console.log('```');
  excused.forEach((e) => console.log(e));
  console.log('```');
}
if (notApplied.length) {
  console.log('\nException lines not applied:');
  console.log('```');
  notApplied.forEach((n) => console.log(n));
  console.log('```');
}
process.exit(blocked.length ? 1 : 0);
