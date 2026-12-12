/**
 * Run 6 R4b (PLT-54, A10: browser-side header mapping only): compares the header row of a CSV file with an import template's columns, in the
 * browser. Pure functions, no I/O; nothing is uploaded or saved. The import wizard (and its server dry run) stays the only path that writes.
 */

export interface HeaderMatch { column: string; required: boolean; header: string | null }
export interface HeaderMap { columns: HeaderMatch[]; missing: string[]; unknown: string[]; duplicates: string[] }

/** A header or column name compared loosely: case, surrounding space, spaces, hyphens and dots do not matter ("Location code" = "location_code"). */
export function normalizeHeader(h: string): string {
  return h.replace(/^﻿/, '').trim().toLowerCase().replace(/[\s\-.]+/g, '_').replace(/_+/g, '_').replace(/^_|_$/g, '');
}

/** The cells of the first line of a CSV text (RFC 4180 quotes: "a,b" is one cell, "" is a quote). */
export function headerCells(csv: string): string[] {
  const text = csv.replace(/^﻿/, '');
  const cells: string[] = [];
  let cur = '';
  let quoted = false;
  for (let i = 0; i < text.length; i++) {
    const ch = text[i];
    if (quoted) {
      if (ch === '"' && text[i + 1] === '"') { cur += '"'; i++; }
      else if (ch === '"') quoted = false;
      else cur += ch;
      continue;
    }
    if (ch === '"') quoted = true;
    else if (ch === ',') { cells.push(cur); cur = ''; }
    else if (ch === '\n' || ch === '\r') break;
    else cur += ch;
  }
  cells.push(cur);
  const out = cells.map((c) => c.trim());
  return out.length === 1 && out[0] === '' ? [] : out;
}

/** Maps the file's headers onto the template columns: each column with the header that names it (or null), the missing required columns,
 *  the headers the template does not use and the headers given twice. */
export function mapHeaders(headers: string[], required: string[], optional: string[] = []): HeaderMap {
  const byKey = new Map<string, string>();
  const duplicates: string[] = [];
  for (const h of headers) {
    const k = normalizeHeader(h);
    if (!k) continue;
    if (byKey.has(k)) duplicates.push(h);
    else byKey.set(k, h);
  }
  const used = new Set<string>();
  const columns: HeaderMatch[] = [...required.map((c) => ({ c, r: true })), ...optional.map((c) => ({ c, r: false }))].map(({ c, r }) => {
    const k = normalizeHeader(c);
    const header = byKey.get(k) ?? null;
    if (header !== null) used.add(k);
    return { column: c, required: r, header };
  });
  return {
    columns,
    missing: columns.filter((c) => c.required && c.header === null).map((c) => c.column),
    unknown: [...byKey.entries()].filter(([k]) => !used.has(k)).map(([, h]) => h),
    duplicates,
  };
}
