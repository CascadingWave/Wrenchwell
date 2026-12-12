#!/usr/bin/env node
// Run 16 R3 (FX16-6, F1733 b, RS-R16-6): scrub E2E failure artifacts of the dev and operator passwords.
//
// Usage: node scripts/dev/scrub-e2e-results.mjs <results folder>
// Reads the password VALUES from the files named by WW_E2E_PASSWORD_FILE and WW_E2E_OPERATOR_PASSWORD_FILE (both required; values trimmed)
// and the optional value WW_MOBILE_E2E_PASSWORD. Every text artifact (.md .txt .json .log .html .yml) under the folder has each value replaced
// by "[redacted]" (literal, not a pattern; also its URL-encoded form); every trace.zip is deleted (a trace can hold typed values in any encoding).
// OR16: then EVERY remaining file of any type is scanned as bytes for each value in UTF-8, UTF-16LE and URL-encoded form: a value still present
// (an artifact that cannot be redacted in place: another encoding, a screenshot, a video, an archive) makes the run exit 1 and names the file
// (never the value), so a person deletes or keeps it knowingly (flagged, never silently deleted).
// Exit codes: 0 clean, 1 a value remains, 2 usage or configuration error (fails closed: a missing variable or file is an error).
// Nothing here prints a password value.
import { existsSync, readFileSync, readdirSync, rmSync, statSync, writeFileSync } from 'node:fs';
import { extname, join } from 'node:path';

const TEXT = new Set(['.md', '.txt', '.json', '.log', '.html', '.yml']);
const REDACTED = '[redacted]';

function fail(message, code = 2) {
  process.stderr.write(`scrub-e2e-results: ${message}\n`);
  process.exit(code);
}

function valueFromFile(variable) {
  const path = process.env[variable];
  if (!path) fail(`${variable} is not set`);
  if (!existsSync(path)) fail(`${variable} names a file that does not exist`);
  const value = readFileSync(path, 'utf8').trim();
  if (!value) fail(`${variable} names an empty file`);
  return value;
}

function walk(dir) {
  const out = [];
  for (const name of readdirSync(dir)) {
    const p = join(dir, name);
    if (statSync(p).isDirectory()) out.push(...walk(p));
    else out.push(p);
  }
  return out;
}

const folder = process.argv[2];
if (!folder) fail('usage: node scrub-e2e-results.mjs <results folder>');
const values = [valueFromFile('WW_E2E_PASSWORD_FILE'), valueFromFile('WW_E2E_OPERATOR_PASSWORD_FILE')];
const mobile = (process.env['WW_MOBILE_E2E_PASSWORD'] ?? '').trim();
if (mobile) values.push(mobile);
if (!existsSync(folder)) {
  process.stdout.write('scrub-e2e-results: no results folder; nothing to scrub\n');
  process.exit(0);
}

// OR16 (review R3, secret handling, conservative): every value is looked for in UTF-8, UTF-16LE and URL-encoded (UTF-8) form; CSE16-4 adds base64.
// URL-encoded with upper-case and with lower-case percent escapes (both are valid and both occur in recorded requests)
const urlForms = (v) => [encodeURIComponent(v), encodeURIComponent(v).replace(/%[0-9A-F]{2}/g, (m) => m.toLowerCase())];
const forms = (v) => [Buffer.from(v, 'utf8'), Buffer.from(v, 'utf16le'), ...urlForms(v).map((u) => Buffer.from(u, 'utf8'))].filter((b, i, all) => all.findIndex((x) => x.equals(b)) === i);
// CSE16-4: base64 (reporter attachments are embedded as base64): the value at each of the three byte alignments inside a larger blob; only the
// characters that depend on the value alone are kept (the first and last 4 can mix with the neighbouring bytes)
const base64Forms = (v) => [0, 1, 2].map((k) => {
  const b64 = Buffer.concat([Buffer.alloc(k), Buffer.from(v, 'utf8')]).toString('base64');
  return Buffer.from(b64.slice(k === 0 ? 0 : 4, b64.length - 4), 'utf8');
}).filter((b) => b.length >= 8);
const needles = values.flatMap((v) => [...forms(v), ...base64Forms(v)]);
const holds = (bytes) => needles.some((n) => bytes.includes(n));

// Run 17 R1 (FX17-2, F1901): a Playwright storage state (session cookies are credentials) never stays in the results: a file named
// storage_*.json, or any .json whose content is a storage state (a cookies array), is deleted and counted.
function isStorageState(file) {
  const base = file.split(/[\\/]/).pop().toLowerCase();
  if (base.startsWith('storage_') && base.endsWith('.json')) return true;
  if (extname(file).toLowerCase() !== '.json') return false;
  try { const j = JSON.parse(readFileSync(file, 'utf8')); return !!j && typeof j === 'object' && Array.isArray(j.cookies); } catch { return false; }
}

let scrubbed = 0;
let traces = 0;
let states = 0;
for (const file of walk(folder)) {
  if (file.toLowerCase().endsWith('trace.zip')) {
    rmSync(file, { force: true });
    traces++;
    continue;
  }
  if (isStorageState(file)) {
    rmSync(file, { force: true });
    states++;
    continue;
  }
  if (TEXT.has(extname(file).toLowerCase())) {
    // a text artifact: the UTF-8 value and its URL-encoded form are replaced in place (the readable rest of the report is kept)
    const text = readFileSync(file, 'utf8');
    let next = text;
    for (const v of values) { next = next.split(v).join(REDACTED); for (const u of urlForms(v)) next = next.split(u).join(REDACTED); }
    if (next !== text) {
      writeFileSync(file, next, 'utf8');
      scrubbed++;
    }
  }
}

const remaining = [];
for (const file of walk(folder)) {
  if (holds(readFileSync(file))) remaining.push(file);
}

process.stdout.write(`scrub-e2e-results: ${scrubbed} file(s) scrubbed, ${traces} trace.zip deleted, ${states} storage state(s) deleted\n`);
if (remaining.length) {
  for (const file of remaining) process.stderr.write(`scrub-e2e-results: a password value remains in ${file}\n`);
  process.exit(1);
}
