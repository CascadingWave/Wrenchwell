#!/usr/bin/env node
// Requirement closure workbook generator (Wrenchwell Run 1, R6). Node built-ins only.
// Reads every entry in docs/requirements/entries/*.md (front matter status, acceptance scenarios) and searches the test
// sources for evidence: a test whose name, title or the comments just above it name the entry and the scenario
// (accepted forms: "PLT-09 AC1", "PLT-09 AC1/AC2", "AST02_S1_S2_...", "AST-08 S7", "AST-04 Scenario 5").
// A comment directly above a C# class names evidence for every test in that class.
// Writes docs/traceability/requirements.md. Run from anywhere: node tools/traceability/requirements-workbook.mjs
// The notes below (NOTES) are hand-maintained context for GAP rows; everything else is derived from disk.
import { readFileSync, writeFileSync, readdirSync, statSync, mkdirSync } from 'node:fs';
import { dirname, join, relative, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '..', '..');
const entriesDir = join(root, 'docs', 'requirements', 'entries');
const out = join(root, 'docs', 'traceability', 'requirements.md');
const testRoots = ['backend/tests', 'frontend/src', 'frontend/e2e'];

// Hand-maintained notes for scenarios whose evidence is owed by a later step (key "ENTRY" or "ENTRY#n").
const NOTES = {
  'PLT-01': 'R6a packaging (images, compose, installer document) and integrator packaged-stack checks',
  'PLT-02': 'R6a upgrade script with pre-upgrade backup and rollback; integrator walk (O4)',
  'PLT-03': 'R6a backup and restore scripts; real restore into a clean database (D75)',
  'PLT-04': 'integrator packaged-stack no-egress proof (D74); structural scan exists',
  'PLT-07': 'documentation delivered by R6b (docs/security/); release-artifact and port-consistency check owed by the integrator',
  'PLT-25': 'release scan job and report owed by R6a/integrator; inventory in docs/licence-register.md, currency in docs/library-currency.md (R6b)',
  'PLT-40': 'generator delivered by R6b (tools/schema-doc); drift check against a migrated database and the release step owed by the integrator',
  'PLT-41': 'restore into an empty environment (AC2) lands with the R6 restore test (D31, D75)',
  'PLT-46': 'operator backup register exists; real backup/restore evidence owed by R6a/integrator',
  'PLT-51': 'runbooks delivered by R6b (docs/runbooks/); walk records owed by the integrator',
  'PLT-17': 'identity gaps assigned to builder R6c', 'PLT-18': 'identity gaps assigned to builder R6c',
  'PLT-19': 'identity gaps assigned to builder R6c', 'PLT-20': 'identity gaps assigned to builder R6c',
  'PLT-21': 'identity gaps assigned to builder R6c', 'PLT-34': 'service-account part (PLT-20) assigned to builder R6c',
  // R6d named gaps (PLT-06 AC4, PLT-11 AC4, PLT-12 AC4, PLT-22 AC8, PLT-23 AC1, PLT-24 AC1, PLT-28 AC2, PLT-37 AC7, PLT-41 AC5,
  // PLT-49 AC1/AC3) are delivered with named tests in Operations/R6dClosureTests.cs and Identity/R6dSecurityTests.cs
  'PLT-10#5': 'no CI pipeline in the repository: the isolation suite runs in the suite of record on every integrator build; deviation or pipeline evidence owed by the integrator',
};

// ---------- entries ----------
function readEntries() {
  return readdirSync(entriesDir).filter((f) => f.endsWith('.md')).sort().map((f) => {
    const text = readFileSync(join(entriesDir, f), 'utf8');
    const fm = text.match(/^---\r?\n([\s\S]*?)\r?\n---/)?.[1] ?? '';
    const field = (k) => (fm.match(new RegExp(`^${k}:\\s*"?(.*?)"?\\s*$`, 'm')) || [, ''])[1];
    const acc = (text.split(/^## Acceptance\s*$/m)[1] || '').split(/^## /m)[0];
    const scenarios = [];
    for (const m of acc.matchAll(/^### ([A-Z]{3}-\d{2})-(AC|S)(\d+):\s*(.*)$/gm)) scenarios.push({ n: +m[3], label: `${m[2]}${m[3]}`, title: m[4].trim() });
    for (const m of acc.matchAll(/^\*\*Scenario (\d+):\s*(.*?)\*\*\s*$/gm)) scenarios.push({ n: +m[1], label: `S${m[1]}`, title: m[2].trim() });
    return { id: field('id'), title: field('title'), status: field('status'), priority: field('priority'), phase: field('phase'), scenarios, file: f };
  });
}

// ---------- tests ----------
function walk(dir, acc = []) {
  let names; try { names = readdirSync(dir); } catch { return acc; }
  for (const n of names) {
    if (n === 'node_modules' || n === 'bin' || n === 'obj' || n.startsWith('.')) continue;
    const p = join(dir, n);
    if (statSync(p).isDirectory()) walk(p, acc);
    else if (/\.cs$/.test(n) || /\.spec\.ts$/.test(n)) acc.push(p);
  }
  return acc;
}
// refs in a text: [{entry:'PLT-09', n:[1,2]}]
function refs(text) {
  const found = [];
  const re = /\b(AST|PLT)[-_ ]?(\d{2})(?![\d])((?:[\s_/,&+(-]*(?:and|or)?[\s_/,&+-]*(?:AC|S|Scenario\s?)\d+)+)/g;
  for (const m of text.matchAll(re)) {
    const entry = `${m[1]}-${m[2]}`;
    const nums = [];
    let prev = null;
    for (const t of m[3].matchAll(/(-)?\s*(?:AC|S|Scenario\s?)(\d+)/g)) {
      const v = +t[2];
      if (t[1] && prev !== null && v > prev && v - prev < 15) { for (let k = prev + 1; k <= v; k++) nums.push(k); }
      else nums.push(v);
      prev = v;
    }
    found.push({ entry, n: nums });
  }
  return found;
}
const entryRefs = (text) => [...new Set([...text.matchAll(/\b(AST|PLT)[-_ ]?(\d{2})(?!\d)/g)].map((m) => `${m[1]}-${m[2]}`))];
function readTests() {
  const tests = [];
  for (const r of testRoots) for (const file of walk(join(root, r))) {
    const rel = relative(root, file).replace(/\\/g, '/');
    const lines = readFileSync(file, 'utf8').split(/\r?\n/);
    const isCs = rel.endsWith('.cs');
    const above = (i, max) => { const c = []; for (let k = i - 1; k >= 0 && k >= i - max; k--) { const l = lines[k].trim(); if (l.startsWith('//') || l.startsWith('[') || l.startsWith('*') || l.startsWith('/*')) c.unshift(l); else if (l === '') continue; else break; } return c.join(' '); };
    if (isCs) {
      let cls = null; let clsRefs = []; let clsEntries = [];
      for (let i = 0; i < lines.length; i++) {
        const l = lines[i];
        const cm = l.match(/^\s*(?:public |internal )?(?:sealed |abstract |static )*(?:partial )?class (\w+)/);
        if (cm) { cls = cm[1]; clsRefs = refs(above(i, 12)); clsEntries = entryRefs(above(i, 12)); continue; }
        const mm = l.match(/^\s*public (?:async )?(?:Task|void|ValueTask)\s+(\w+)\s*\(/);
        if (mm && /\[(Fact|Theory)/.test(above(i, 8) + ' ' + (lines[i - 1] || ''))) {
          const ctx = `${mm[1]} ${above(i, 8)}`;
          tests.push({ file: rel, name: `${cls ? cls + '.' : ''}${mm[1]}`, refs: [...refs(ctx), ...clsRefs.map((x) => ({ ...x, viaClass: true }))], entries: [...entryRefs(ctx), ...clsEntries] });
        }
      }
    } else {
      for (let i = 0; i < lines.length; i++) {
        const tm = lines[i].match(/^\s*(?:it|test)(?:\.\w+)?\(\s*(['`"])(.*?)\1/);
        if (tm) tests.push({ file: rel, name: tm[2], refs: refs(`${tm[2]} ${above(i, 4)}`), entries: entryRefs(`${tm[2]} ${above(i, 4)}`) });
        const dm = lines[i].match(/^\s*(?:describe|test\.describe)\(\s*(['`"])(.*?)\1/);
        if (dm) { const dr = refs(dm[2]); if (dr.length) tests.push({ file: rel, name: `${dm[2]} (describe block)`, refs: dr, entries: [] }); }
      }
    }
  }
  return tests;
}

// ---------- workbook ----------
const entries = readEntries();
const tests = readTests();
const evidence = new Map(); // "PLT-09#1" -> [test label]
for (const t of tests) for (const r of t.refs) for (const n of r.n) {
  const k = `${r.entry}#${n}`;
  if (!evidence.has(k)) evidence.set(k, new Set());
  evidence.get(k).add(`\`${t.file.split('/').pop()}\`: ${t.name}${r.viaClass ? ' (class)' : ''}`);
}

// tests that name an entry without a scenario number: candidate evidence for that entry's GAP rows
const candidates = new Map();
for (const t of tests) for (const en of t.entries) {
  if (t.refs.some((r) => r.entry === en)) continue;
  if (!candidates.has(en)) candidates.set(en, new Set());
  candidates.get(en).add(`\`${t.file.split('/').pop()}\`: ${t.name}`);
}
const candNote = (id) => { const c = candidates.get(id)?.size || 0; return c ? `${c} test(s) name ${id} without a scenario number (listed under the entry): confirm which covers it, then name it or record a deviation` : ''; };
const L = [];
const gaps = [];
let scenarioCount = 0, covered = 0;
for (const e of entries) {
  for (const s of e.scenarios) { scenarioCount++; const ev = evidence.get(`${e.id}#${s.n}`); if (ev && ev.size) covered++; else gaps.push({ e, s }); }
}
L.push('# Requirement closure workbook (Wrenchwell Run 1, slice S1)', '');
L.push('Generated by `node tools/traceability/requirements-workbook.mjs` from `docs/requirements/entries/` and the test sources (`backend/tests`, `frontend/src`, `frontend/e2e`). Regenerate after every merge; do not edit by hand. The entry files remain the single source of requirement status: this workbook only reads them.', '');
L.push('**How evidence is found.** A test counts as evidence for a scenario when its name, its title, or the comment lines directly above it name the entry and the scenario number (for example `PLT-09 AC1`, `PLT-09 AC1/AC2`, `AST02_S1_S2_...`, `AST-08 S7`). A comment above a C# test class counts for the class (marked "(class)"). Scenario prefixes AC and S are treated alike. A test that covers a scenario without naming it is not found: such a GAP row may be a naming gap rather than a missing test; the integrator confirms each GAP by reading the scenario.', '');
L.push('**Closure rule (D77).** An entry is Resolved only when every scenario is met and tested; a scenario genuinely outside S1 or needing the licensee\'s environment carries a recorded deviation (scenario, reason, follow-on) instead.', '');
L.push(`**Totals:** ${entries.length} entries (${entries.filter((e) => e.status === 'Resolved').length} Resolved, ${entries.filter((e) => e.status !== 'Resolved').length} Open), ${scenarioCount} scenarios, ${covered} with named test evidence, ${scenarioCount - covered} GAP. Tests scanned: ${tests.length}.`, '');
L.push('## Index', '', '| Entry | Title | Priority | Status | Scenarios | With evidence | GAP |', '|---|---|---|---|---|---|---|');
for (const e of entries) {
  const g = e.scenarios.filter((s) => !(evidence.get(`${e.id}#${s.n}`)?.size)).length;
  L.push(`| [${e.id}](#${e.id.toLowerCase()}) | ${e.title.replace(/\|/g, '\\|')} | ${e.priority} | ${e.status} | ${e.scenarios.length} | ${e.scenarios.length - g} | ${g || ''} |`);
}
L.push('');
for (const e of entries) {
  L.push(`## ${e.id}`, '', `**${e.title}** - priority ${e.priority}, phase ${e.phase}, status **${e.status}** (\`docs/requirements/entries/${e.file}\`)${NOTES[e.id] ? `. Note: ${NOTES[e.id]}.` : ''}`, '');
  if (!e.scenarios.length) { L.push('No acceptance scenarios found in the entry file.', ''); continue; }
  const candAll = [...(candidates.get(e.id) || [])].sort();
  if (candAll.length) L.push(`Tests naming ${e.id} without a scenario number (candidate evidence for GAP rows): ${candAll.slice(0, 12).join('; ')}${candAll.length > 12 ? `; (+${candAll.length - 12} more)` : ''}`, '');
  L.push('| Scenario | Title | Evidence (test) | Verdict |', '|---|---|---|---|');
  for (const s of e.scenarios) {
    const ev = [...(evidence.get(`${e.id}#${s.n}`) || [])].sort();
    const shown = ev.slice(0, 5).join('<br>') + (ev.length > 5 ? `<br>(+${ev.length - 5} more)` : '');
    const note = NOTES[`${e.id}#${s.n}`] || NOTES[e.id];
    const verdict = ev.length ? 'evidence' : `GAP: no test names ${e.id} ${s.label}${note ? `; ${note}` : candNote(e.id) ? `; ${candNote(e.id)}` : ''}`;
    L.push(`| ${s.label} | ${s.title.replace(/\|/g, '\\|')} | ${shown || '-'} | ${verdict} |`);
  }
  L.push('');
}
L.push('## GAP list', '', 'Rows that say "test(s) name ... without a scenario number" are most likely naming gaps: the R1-R3 tests were named per entry rather than per scenario, and the module isolation suites cover the "Another organization gets 404" scenarios without naming each one. Rows owed by an R6 builder or the integrator are expected to close in R6. Deferred-scenario rows ("... is deferred") need a recorded deviation under D77, not a test.', '', '| Entry | Status | Scenario | Title | Owed by / note |', '|---|---|---|---|---|');
for (const { e, s } of gaps) L.push(`| ${e.id} | ${e.status} | ${s.label} | ${s.title.replace(/\|/g, '\\|')} | ${NOTES[`${e.id}#${s.n}`] || NOTES[e.id] || candNote(e.id) || 'no test names the entry or the scenario: add a test or record a deviation'} |`);
L.push('');
mkdirSync(dirname(out), { recursive: true });
writeFileSync(out, L.join('\n'), 'utf8');
console.log(`wrote docs/traceability/requirements.md: ${entries.length} entries, ${scenarioCount} scenarios, ${covered} with evidence, ${gaps.length} GAP, ${tests.length} tests scanned`);
