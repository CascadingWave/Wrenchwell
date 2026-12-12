#!/usr/bin/env node
// Wrenchwell PDM generator (decision D01).
// Reads the Gate 1 Physical Data Model (docs/architecture/Wrenchwell_PDM_v1.html), the single structured
// source of the schema, and writes:
//   backend/src/Wrenchwell.Data/Migrations/Sql/Mxxx_generated.sql  (tables, keys, indexes, RLS, grants, triggers)
//   backend/src/Wrenchwell.Data/Generated/Entities.g.cs            (one class per table)
//   backend/src/Wrenchwell.Data/Generated/GeneratedModel.g.cs      (EF Core mapping)
//   backend/src/Wrenchwell.Data/Generated/SchemaCatalog.g.cs       (table facts for the CI guards and tests)
// Hand-written controls the PDM describes in prose (constraint triggers, partitions, functions) live next to the
// generated files as Mxxx_controls.sql. Never edit generated output; re-run: node tools/pdm-gen/gen.mjs
// Applied migrations are frozen by the checksum test (Wrenchwell.Tests.Structural), so a regenerated file that
// differs from an applied one fails the build: schema changes go in a new migration group.
import { readFileSync, writeFileSync, mkdirSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '..', '..');
const pdmPath = join(root, 'docs', 'architecture', 'Wrenchwell_PDM_v1.html');
const dataDir = join(root, 'backend', 'src', 'Wrenchwell.Data');
const sqlDir = join(dataDir, 'Migrations', 'Sql');
const genDir = join(dataDir, 'Generated');

const decode = (s) => s
  .replace(/<[^>]+>/g, '')
  .replace(/&lt;/g, '<').replace(/&gt;/g, '>').replace(/&quot;/g, '"').replace(/&#39;/g, "'").replace(/&amp;/g, '&')
  .trim();

const html = readFileSync(pdmPath, 'utf8');
const sectionRe = /<section class="tbl" id="t-([^"]+)">([\s\S]*?)<\/section>/g;
const tables = [];
for (const m of html.matchAll(sectionRe)) {
  const body = m[2];
  const name = decode(body.match(/<h4>([\s\S]*?)<\/h4>/)[1]);
  const [schema, table] = name.split('.');
  const badges = [...body.matchAll(/<span class="badge[^"]*">([\s\S]*?)<\/span>/g)].map((b) => decode(b[1]));
  const group = badges.find((b) => /^M\d{3}$/.test(b));
  const columns = [];
  for (const r of body.matchAll(/<tr(?: class="std")?><td><b>([^<]+)<\/b><\/td><td>([^<]*)<\/td><td>([^<]*)<\/td><td class='cons'>([\s\S]*?)<\/td><td>([\s\S]*?)<\/td><\/tr>/g)) {
    const note = decode(r[5]);
    const added = note.match(/\(added by (M\d{3})\)/);
    columns.push({ name: r[1], type: decode(r[2]), notNull: decode(r[3]) === 'NOT NULL', cons: decode(r[4]), note, addedBy: added ? added[1] : null });
  }
  const pre = decode((body.match(/<pre>([\s\S]*?)<\/pre>/) || [, ''])[1]);
  const statements = pre.split('\n').map((l) => l.trim()).filter((l) => l && !l.startsWith('--'));
  const ctlText = decode(body.match(/<p class='ctl'>([\s\S]*?)<\/p>/)[1]).replace(/^Controls\.\s*/, '');
  const ctl = {};
  for (const part of ctlText.split(' | ')) {
    const i = part.indexOf(':');
    ctl[part.slice(0, i).trim()] = part.slice(i + 1).trim();
  }
  tables.push({ schema, table, full: name, badges, group, columns, statements, ctl });
}
if (tables.length !== 114) throw new Error(`expected 114 tables in the PDM, found ${tables.length}`);

const groupOf = new Map(tables.map((t) => [t.full, t.group]));
const groups = [...new Set(tables.map((t) => t.group))].sort();
const groupNames = {
  M002: 'PlatformRegistry', M003: 'LocationsSitesFiles', M004: 'IdentityAndAccess', M005: 'Audit',
  M006: 'RetentionRulesConfiguration', M007: 'NotificationsJobsIdempotency', M008: 'AssetCore',
  M009: 'DocumentsMetersReadings', M010: 'ImportStaging',
};
const out = Object.fromEntries(groups.map((g) => [g, { tables: [], alters: [], fks: [], indexes: [], rls: [], grants: [], triggers: [] }]));
const maxGroup = (a, b) => (a > b ? a : b);

// ---------- SQL ----------
const colDdl = (c) => {
  const parts = [`${c.name} ${c.type}`];
  let generated = null;
  for (const piece of c.cons ? c.cons.split(/;\s+(?=DEFAULT |CHECK |GENERATED )/) : []) {
    if (piece.startsWith('DEFAULT ')) parts.push(piece);
    else if (piece.startsWith('CHECK ')) parts.push(`CHECK (${piece.slice(6)})`);
    else if (piece.startsWith('GENERATED ')) generated = piece;
    else throw new Error(`unknown column constraint on ${c.name}: ${piece}`);
  }
  if (generated) parts.splice(1, 0, generated);
  if (c.notNull) parts.push('NOT NULL');
  return parts.join(' ');
};

const policySql = (t) => {
  const tbl = t.full;
  const ctx = "NULLIF(current_setting('app.org_id', true), '')::uuid";
  const rls = t.ctl.RLS || '';
  if (rls.startsWith('none')) return [];
  const s = [`ALTER TABLE ${tbl} ENABLE ROW LEVEL SECURITY;`, `ALTER TABLE ${tbl} FORCE ROW LEVEL SECURITY;`];
  const tenant = `CREATE POLICY ww_tenant_isolation ON ${tbl} AS PERMISSIVE FOR ALL TO ww_app USING (org_id = ${ctx}) WITH CHECK (org_id = ${ctx});`;
  if (rls === 'FORCE, ww_tenant_isolation') s.push(tenant);
  else if (rls === 'FORCE, dual-scope policies') {
    s.push(`CREATE POLICY ww_dual_read ON ${tbl} FOR SELECT TO ww_app USING (org_id IS NULL OR org_id = ${ctx});`);
    s.push(`CREATE POLICY ww_dual_write ON ${tbl} FOR INSERT TO ww_app WITH CHECK (org_id = ${ctx});`);
    s.push(`CREATE POLICY ww_dual_update ON ${tbl} FOR UPDATE TO ww_app USING (org_id = ${ctx}) WITH CHECK (org_id = ${ctx});`);
    s.push(`CREATE POLICY ww_owner_system ON ${tbl} FOR ALL TO ww_owner USING (org_id IS NULL) WITH CHECK (org_id IS NULL);`);
  } else if (rls === 'FORCE, operator-only policy') {
    s.push(`CREATE POLICY ww_operator_all ON ${tbl} FOR ALL TO ww_operator USING (true) WITH CHECK (true);`);
  } else if (rls === 'FORCE, tenant policy + operator read') {
    s.push(tenant, `CREATE POLICY ww_operator_read ON ${tbl} FOR SELECT TO ww_operator USING (true);`);
  } else if (rls === 'FORCE, tenant policy + operator all') {
    s.push(tenant, `CREATE POLICY ww_operator_all ON ${tbl} FOR ALL TO ww_operator USING (true) WITH CHECK (true);`);
  } else throw new Error(`unknown RLS class on ${tbl}: ${rls}`);
  return s;
};

const grantSql = (t, role) => {
  const spec = t.ctl[role];
  if (!spec || spec === 'no privilege') return [];
  // e.g. "SELECT, INSERT, UPDATE (last_seq, last_hash, updated_at)" or "SELECT (id, code, ...)"
  const privs = [...spec.matchAll(/(SELECT|INSERT|UPDATE|DELETE)(\s*\([^)]*\))?/g)].map((p) => p[1] + (p[2] ? ' ' + p[2].trim() : ''));
  return [`GRANT ${privs.join(', ')} ON ${t.full} TO ${role};`];
};

const triggerSql = (t) => {
  const spec = t.ctl.triggers || '';
  const s = [];
  for (const m of spec.matchAll(/(tg_\w+)(\(([^)]*)\))?/g)) {
    const fn = m[1];
    const args = m[3] ? m[3].split(',').map((a) => `'${a.trim()}'`).join(', ') : '';
    const schemaOf = { tg_guard_retention_delete: 'rules', tg_audit_chain_check: 'audit' }[fn] || 'platform';
    const timing = {
      tg_bump_row_version: 'BEFORE UPDATE', tg_reject_delete: 'BEFORE DELETE', tg_reject_update: 'BEFORE UPDATE',
      tg_reject_update_delete: 'BEFORE UPDATE OR DELETE', tg_immutable_keys: 'BEFORE UPDATE', tg_immutable: 'BEFORE UPDATE',
      tg_guard_retention_delete: 'BEFORE DELETE', tg_audit_chain_check: 'BEFORE INSERT', tg_reject_truncate: 'BEFORE TRUNCATE',
    }[fn];
    if (!timing) throw new Error(`unknown trigger ${fn} on ${t.full}`);
    const level = fn === 'tg_reject_truncate' ? 'FOR EACH STATEMENT' : 'FOR EACH ROW';
    s.push(`CREATE TRIGGER ${fn} ${timing} ON ${t.full} ${level} EXECUTE FUNCTION ${schemaOf}.${fn}(${args});`);
  }
  return s;
};

const refersTo = (stmt, col) => new RegExp(`\\b${col}\\b`).test(stmt);
for (const t of tables) {
  const g = out[t.group];
  const deferredCols = t.columns.filter((c) => c.addedBy);
  const cols = t.columns.filter((c) => !c.addedBy).map((c) => '  ' + colDdl(c));
  const partitioned = t.badges.includes('partitioned');
  g.tables.push(`CREATE TABLE ${t.full} (\n${cols.join(',\n')}\n)${partitioned ? ' PARTITION BY RANGE (occurred_at)' : ''};`);
  for (const c of deferredCols) out[c.addedBy].tables.push(`ALTER TABLE ${t.full} ADD COLUMN ${colDdl(c)};`);
  for (const stmt of t.statements) {
    const deferredBy = deferredCols.find((c) => refersTo(stmt, c.name));
    let target = deferredBy ? deferredBy.addedBy : t.group;
    const ref = stmt.match(/REFERENCES (\w+\.\w+)/);
    if (ref) {
      const refGroup = groupOf.get(ref[1]);
      if (!refGroup) throw new Error(`FK to unknown table ${ref[1]}`);
      target = maxGroup(target, refGroup);
      out[target].fks.push(stmt);
    } else if (/^ALTER TABLE/.test(stmt)) out[target].alters.push(stmt);
    else if (/^CREATE (UNIQUE )?INDEX/.test(stmt)) out[target].indexes.push(stmt);
    else throw new Error(`unclassified statement on ${t.full}: ${stmt}`);
  }
  g.rls.push(...policySql(t));
  g.grants.push(`REVOKE ALL ON ${t.full} FROM PUBLIC;`, ...grantSql(t, 'ww_app'), ...grantSql(t, 'ww_operator'));
  g.triggers.push(...triggerSql(t));
}

mkdirSync(sqlDir, { recursive: true });
mkdirSync(genDir, { recursive: true });
const header = (g) => `-- GENERATED by tools/pdm-gen/gen.mjs from docs/architecture/Wrenchwell_PDM_v1.html. Do not edit.\n-- Migration group ${g} (${groupNames[g]}). Runs as ww_owner.\n`;
for (const g of groups) {
  const o = out[g];
  const body = [
    header(g),
    '-- tables', ...o.tables, '',
    '-- keys, uniques and table checks', ...o.alters, '',
    '-- foreign keys', ...o.fks, '',
    '-- indexes', ...o.indexes, '',
    '-- row level security', ...o.rls, '',
    '-- privileges', ...o.grants, '',
    '-- triggers', ...o.triggers, '',
  ].join('\n');
  writeFileSync(join(sqlDir, `${g}_${groupNames[g]}.generated.sql`), body.replace(/\r/g, ''), 'utf8');
}

// ---------- C# ----------
const pascal = (s) => s.split('_').map((p) => p.charAt(0).toUpperCase() + p.slice(1)).join('');
const clrType = (c) => {
  const t = c.type;
  let base;
  if (t === 'uuid') base = 'Guid';
  else if (t === 'timestamptz') base = 'DateTimeOffset';
  else if (t === 'text' || t === 'jsonb') base = 'string';
  else if (t === 'integer') base = 'int';
  else if (t === 'smallint') base = 'short';
  else if (t === 'bigint') base = 'long';
  else if (t === 'boolean') base = 'bool';
  else if (t === 'date') base = 'DateOnly';
  else if (t === 'time') base = 'TimeOnly';
  else if (t === 'bytea') base = 'byte[]';
  else if (t === 'text[]') base = 'string[]';
  else if (t === 'smallint[]') base = 'short[]';
  else if (t === 'inet') base = 'System.Net.IPAddress';
  else if (t === 'cidr') base = 'System.Net.IPNetwork';
  else if (t === 'tsvector') base = 'NpgsqlTypes.NpgsqlTsVector';
  else if (t.startsWith('numeric')) base = 'decimal';
  else throw new Error(`no CLR mapping for ${t}`);
  const refType = ['string', 'byte[]', 'string[]', 'short[]', 'System.Net.IPAddress', 'NpgsqlTypes.NpgsqlTsVector'].includes(base);
  if (!c.notNull) return base + '?';
  return base;
};
const csInit = (c) => {
  const d = (c.cons.match(/(?:^|;\s)DEFAULT ([^;]+)/) || [])[1];
  const t = clrType(c);
  if (d && !/^now\(\)$/.test(d)) {
    if (t.endsWith('[]') && /^'\{\}'(::(text|smallint)\[\])?$/.test(d)) return ' = [];';
    if (/^'([^']*)'(::jsonb)?$/.test(d)) return ` = "${d.match(/^'([^']*)'/)[1]}";`;
    if (/^(true|false)$/.test(d)) return ` = ${d};`;
    if (/^-?\d+(\.\d+)?$/.test(d)) return ` = ${d}${t.startsWith('decimal') ? 'm' : ''};`;
    if (/^'\{\}'::(text|smallint)\[\]$/.test(d)) return ` = [];`;
  }
  if (c.notNull && ['string', 'byte[]', 'string[]', 'short[]', 'System.Net.IPAddress', 'NpgsqlTypes.NpgsqlTsVector'].includes(t)) return ' = default!;';
  return '';
};

const cls = [];
const map = [];
const catalog = [];
for (const t of tables) {
  const name = pascal(t.table);
  const has = (n) => t.columns.some((c) => c.name === n);
  const orgCol = t.columns.find((c) => c.name === 'org_id');
  const ifaces = [];
  if (orgCol && orgCol.notNull) ifaces.push('ITenantOwned');
  if (orgCol && !orgCol.notNull) ifaces.push('IOptionalOrg');
  if (has('row_version')) ifaces.push('IVersioned');
  if (has('created_by') && has('updated_by')) ifaces.push('IAuditColumns');
  cls.push(`/// <summary>${t.full} (${t.group}).</summary>\npublic partial class ${name}${ifaces.length ? ' : ' + ifaces.join(', ') : ''}\n{`);
  const lines = [];
  lines.push(`        modelBuilder.Entity<${name}>(e =>\n        {`);
  lines.push(`            e.ToTable("${t.table}", "${t.schema}");`);
  const pk = t.statements.find((s) => / PRIMARY KEY \(/.test(s));
  const pkCols = pk.match(/PRIMARY KEY \(([^)]*)\)/)[1].split(',').map((x) => x.trim());
  lines.push(`            e.HasKey(${pkCols.length === 1 ? `x => x.${pascal(pkCols[0])}` : `x => new { ${pkCols.map((c) => 'x.' + pascal(c)).join(', ')} }`});`);
  for (const c of t.columns) {
    let prop = pascal(c.name);
    if (prop === name) prop += 'Value';
    cls.push(`    public ${clrType(c)} ${prop} { get; set; }${csInit(c)}`);
    const parts = [`e.Property(x => x.${prop}).HasColumnName("${c.name}")`];
    const colType = c.type === 'cidr' || c.type === 'tsvector' ? c.type : c.type;
    parts.push(`.HasColumnType("${colType}")`);
    const gen = c.cons.match(/GENERATED ALWAYS AS \(([\s\S]*)\) STORED/);
    if (gen) parts.push(`.HasComputedColumnSql(${JSON.stringify(gen[1])}, stored: true)`);
    else if (/(^|;\s)DEFAULT now\(\)/.test(c.cons)) {
      parts.push('.HasDefaultValueSql("now()")');
      if (c.name === 'updated_at') parts.push('.ValueGeneratedOnAddOrUpdate()');
    }
    if (c.name === 'row_version') parts.push('.IsConcurrencyToken()');
    lines.push(`            ${parts.join('')};`);
  }
  // Foreign keys as shadow relationships so EF orders inserts by dependency (no navigations, nothing cascades).
  const propOf = (c, owner) => { let p = pascal(c); if (p === owner) p += 'Value'; return p; };
  const sel = (cs, owner) => (cs.length === 1 ? `x => x.${propOf(cs[0], owner)}` : `x => new { ${cs.map((c) => 'x.' + propOf(c, owner)).join(', ')} }`);
  for (const stmt of t.statements) {
    const fk = stmt.match(/FOREIGN KEY \(([^)]*)\) REFERENCES (\w+)\.(\w+) \(([^)]*)\)/);
    if (!fk) continue;
    const cols = fk[1].split(',').map((x) => x.trim());
    if (cols.length === 1 && cols[0] === 'org_id') continue; // the organization FK: tenancy is enforced by RLS, not EF
    const pcols = fk[4].split(',').map((x) => x.trim());
    const principal = pascal(fk[3]);
    lines.push(`            e.HasOne<${principal}>().WithMany().HasForeignKey(${sel(cols, name)}).HasPrincipalKey(${sel(pcols, principal)}).OnDelete(DeleteBehavior.NoAction);`);
  }
  lines.push('        });');
  cls.push('}\n');
  map.push(lines.join('\n'));
  const flags = t.badges.filter((b) => !/^(LDM|M\d)/.test(b));
  catalog.push(`        new("${t.schema}", "${t.table}", "${t.group}", ${orgCol ? 'true' : 'false'}, ${orgCol ? (orgCol.notNull ? 'true' : 'false') : 'false'}, "${(t.ctl.RLS || '').replace(/"/g, "'")}", new[] { ${flags.map((f) => JSON.stringify(f)).join(', ')} }, typeof(Wrenchwell.Data.Entities.${name})),`);
}

const autogen = '// <auto-generated>GENERATED by tools/pdm-gen/gen.mjs from docs/architecture/Wrenchwell_PDM_v1.html. Do not edit.</auto-generated>\n#nullable enable\n';
writeFileSync(join(genDir, 'Entities.g.cs'), `${autogen}namespace Wrenchwell.Data.Entities;\n\n${cls.join('\n')}`.replace(/\r/g, ''), 'utf8');
writeFileSync(join(genDir, 'GeneratedModel.g.cs'), `${autogen}using Microsoft.EntityFrameworkCore;\nusing Wrenchwell.Data.Entities;\n\nnamespace Wrenchwell.Data;\n\npublic static class GeneratedModel\n{\n    public static void Configure(ModelBuilder modelBuilder)\n    {\n${map.join('\n')}\n    }\n}\n`.replace(/\r/g, ''), 'utf8');
writeFileSync(join(genDir, 'SchemaCatalog.g.cs'), `${autogen}namespace Wrenchwell.Data;\n\npublic sealed record TableFact(string Schema, string Table, string Group, bool HasOrgId, bool OrgIdNotNull, string Rls, string[] Flags, System.Type Entity)\n{\n    public string FullName => Schema + "." + Table;\n}\n\npublic static class SchemaCatalog\n{\n    public static readonly TableFact[] Tables =\n    [\n${catalog.join('\n')}\n    ];\n}\n`.replace(/\r/g, ''), 'utf8');

console.log(`tables ${tables.length}; groups ${groups.join(' ')}`);
for (const g of groups) console.log(g, out[g].tables.length, 'table stmts', out[g].fks.length, 'fks');
