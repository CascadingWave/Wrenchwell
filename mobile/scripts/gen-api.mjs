// Run 8 MR8-02 (fn-mob-gen-api): generates src/api/schema.d.ts from the COMMITTED OpenAPI document
// ../docs/api/openapi.v1.json (752+ paths, additive-only policy). --check fails when the generated output differs
// from the committed one (CI drift gate). Node built-ins + the pinned openapi-typescript dev dependency only.
import { readFileSync, writeFileSync, existsSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { dirname, join } from 'node:path';

const here = dirname(fileURLToPath(import.meta.url));
const spec = join(here, '..', '..', 'docs', 'api', 'openapi.v1.json');
const out = join(here, '..', 'src', 'api', 'schema.d.ts');
const check = process.argv.includes('--check');

const openapiTS = (await import('openapi-typescript')).default;
const { astToString } = await import('openapi-typescript');

const ast = await openapiTS(new URL('file:///' + spec.replaceAll('\\', '/')), { exportType: true });
const text = '// GENERATED from docs/api/openapi.v1.json by scripts/gen-api.mjs - do not edit by hand.\n' + astToString(ast);

/**
 * W6-I (K8-116 (9), MR8-02-AC1): the drift message NAMES the drifting path - a path the OpenAPI document has and
 * schema.d.ts lacks (or the reverse), else the path whose block differs first (or the schema.d.ts line, outside a path).
 */
const PathLine = /^ {4}"(\/[^"]*)": \{$/;

function pathsOf(lines) {
  return new Set(lines.map(l => PathLine.exec(l)?.[1]).filter(p => p !== undefined));
}

function driftWhere(currentText, expectedText) {
  const cur = currentText.split('\n');
  const exp = expectedText.split('\n');
  const curPaths = pathsOf(cur);
  const expPaths = pathsOf(exp);
  const missing = [...expPaths].filter(p => !curPaths.has(p));
  const extra = [...curPaths].filter(p => !expPaths.has(p));
  const parts = [];
  if (missing.length > 0) parts.push(`in the OpenAPI document but not in schema.d.ts: ${missing.join(', ')}`);
  if (extra.length > 0) parts.push(`in schema.d.ts but not in the OpenAPI document: ${extra.join(', ')}`);
  if (parts.length > 0) return parts.join('; ');
  let i = 0;
  while (i < cur.length && i < exp.length && cur[i] === exp[i]) i++;
  for (let j = Math.min(i, cur.length - 1); j >= 0; j--) {
    const path = PathLine.exec(cur[j])?.[1];
    if (path !== undefined) return `the definition of ${path} differs (schema.d.ts line ${i + 1})`;
    if (/^export (interface|type) /.test(cur[j])) break; // outside the paths block
  }
  return `schema.d.ts line ${i + 1} differs`;
}

if (check) {
  const current = existsSync(out) ? readFileSync(out, 'utf8') : '';
  if (current.replaceAll('\r\n', '\n') !== text.replaceAll('\r\n', '\n')) {
    const where = driftWhere(current.replaceAll('\r\n', '\n'), text.replaceAll('\r\n', '\n'));
    console.error(`schema.d.ts is out of date with docs/api/openapi.v1.json - ${where}: run npm run gen-api`);
    process.exit(1);
  }
  console.log('schema.d.ts matches the committed OpenAPI document');
} else {
  writeFileSync(out, text, 'utf8');
  console.log(`wrote ${out}`);
}
