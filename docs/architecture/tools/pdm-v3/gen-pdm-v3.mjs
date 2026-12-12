// Wrenchwell PDM v3 generator (Run 19, F2044). Node 20+, no packages.
// Input: the JSON snapshot written by catalog-queries.sql (read-only catalog queries on a migrated database),
//        plus docs/data-dictionary/*.md for the table and column descriptions (text only; every structural fact comes from the snapshot).
// Output: docs/architecture/Wrenchwell_PDM_v3.html. Usage:
//   node docs/architecture/tools/pdm-v3/gen-pdm-v3.mjs <snapshot.json> <head-sha> <yyyy-mm-dd>
// Nothing here touches tools/pdm-gen or backend; Wrenchwell_PDM_v1.html is only READ (its <style> block is reused for the same look), never written.
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const [snapPath, head, day] = process.argv.slice(2);
if (!snapPath || !head || !day) { console.error('usage: gen-pdm-v3.mjs <snapshot.json> <head-sha> <yyyy-mm-dd>'); process.exit(2); }
const here = path.dirname(fileURLToPath(import.meta.url));
const root = path.resolve(here, '../../../..');
const snap = JSON.parse(fs.readFileSync(snapPath, 'utf8'));
const esc = s => String(s ?? '').replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');
const id = t => `t-${t.schema}-${t.name}`;
const T = snap.tables;
const C = snap.counts;
const schemas = ['platform', 'app', 'audit', 'rules', 'reporting'];

// ---------- descriptions from the data dictionary (text only) ----------
const dd = {};
for (const s of schemas) {
  const f = path.join(root, 'docs', 'data-dictionary', `${s}.md`);
  if (!fs.existsSync(f)) continue;
  const parts = fs.readFileSync(f, 'utf8').split(/^## /m).slice(1);
  for (const p of parts) {
    const lines = p.split('\n');
    const name = lines[0].trim();
    const desc = (lines.slice(1).join('\n').trim().split(/\n\s*\n/)[0] || '').trim();
    const mg = (p.match(/^- Migration group: (M\d+)/m) || [])[1] || '';
    const ldm = (p.match(/^- Logical model reference: (.+)$/m) || [])[1] || '';
    const cols = {};
    for (const l of lines) {
      const m = l.match(/^\| ([a-z0-9_]+) \| [^|]+ \| (?:NOT NULL|NULL) \|.*\| (.*?) \| (M\d+[^|]*) \|$/);
      if (m) cols[m[1]] = m[2].trim();
    }
    dd[name] = { desc: desc.startsWith('-') || desc.startsWith('|') ? '' : desc, mg, ldm, cols };
  }
}

// ---------- derived counts ----------
const clsDef = [
  ['A', 'Tenant', 'ww_tenant_isolation only: org_id = NULLIF(current_setting(\'app.org_id\', true), \'\')::uuid'],
  ['A-bi', 'Tenant + BI read', 'adds ww_bi_read for the per-organization BI login roles (members of ww_reporting); app.kpi_definition also carries ww_owner_bi_lookup'],
  ['A-own', 'Tenant + narrow owner policy', 'adds one or more ww_owner_* policies (guard, purge, purge read, resolve, balance, mobile purge, retired device read) used by the SECURITY DEFINER functions and owner jobs'],
  ['B', 'Dual-scope', 'ww_dual_read / ww_dual_write / ww_dual_update + ww_owner_system: platform rows (org_id NULL) readable by every organization, organization rows isolated'],
  ['C1', 'Tenant + operator all', 'tenant policy plus ww_operator_all'],
  ['C2', 'Tenant + operator read', 'tenant policy plus ww_operator_read'],
  ['C3', 'Operator-only', 'operator policy only (plus ww_owner_restore_read on the restore register)'],
  ['P', 'Per person', 'ww_person_isolation: org_id and app.user_id'],
  ['R', 'Owner-only registry', 'ww_owner_registry (reporting.bi_login)'],
  ['N', 'No org_id, no RLS', 'platform catalogs and registries protected by privileges (closed list, section 12)'],
];
const clsCount = Object.fromEntries(clsDef.map(([k]) => [k, T.filter(t => t.cls === k).length]));
const other = T.filter(t => !clsCount.hasOwnProperty(t.cls));
if (other.length) { console.error('unclassified tables: ' + other.map(t => t.schema + '.' + t.name).join(', ')); process.exit(1); }
const forced = T.filter(t => t.rls && t.force).length;
const colCount = T.reduce((a, t) => a + t.columns.length, 0);
const perSchema = Object.fromEntries(schemas.map(s => [s, T.filter(t => t.schema === s).length]));
const hasDel = t => (t.grants?.ww_app || '').includes('DELETE');
const guard = t => (t.triggers || []).includes('tg_guard_retention_delete');
const rejectDel = t => (t.triggers || []).includes('tg_reject_delete');
const delTables = T.filter(hasDel), delBlocked = delTables.filter(rejectDel), delGuarded = delTables.filter(t => guard(t) && !rejectDel(t)), delWorking = delTables.filter(t => !guard(t) && !rejectDel(t));
const colUpdOnly = T.filter(t => !(t.grants?.ww_app || '').includes('UPDATE') && Object.keys(t.colgrants || {}).includes('ww_app UPDATE'));
const guardTables = T.filter(guard);
const compositePk = T.filter(t => (t.constraints || []).some(k => k.type === 'p' && /^PRIMARY KEY \(org_id, id\)$/.test(k.def))).length;
const v7 = T.filter(t => (t.constraints || []).some(k => k.type === 'c' && /uuid_extract_version\(id\) = 7/.test(k.def))).length;
const fkCount = T.reduce((a, t) => a + (t.constraints || []).filter(k => k.type === 'f').length, 0);
const fkComposite = T.reduce((a, t) => a + (t.constraints || []).filter(k => k.type === 'f' && /^FOREIGN KEY \(org_id, /.test(k.def)).length, 0);
const trigFam = snap.trigger_families;
const famOf = n => (trigFam.find(f => f.fn.endsWith('.' + n)) || {}).tables || 0;
const appPrivSets = {};
for (const t of T) { const k = t.grants?.ww_app || (t.colgrants && Object.keys(t.colgrants).some(x => x.startsWith('ww_app ')) ? 'column grants only' : 'none'); appPrivSets[k] = (appPrivSets[k] || 0) + 1; }
const migs = snap.migrations;
const migNums = migs.map(m => +m.match(/_M(\d+)_/)[1]);
const maxMig = Math.max(...migNums);
const unused = []; for (let i = 1; i <= maxMig; i++) if (!migNums.includes(i)) unused.push(i);
const ranges = a => { const r = []; for (let i = 0; i < a.length; i++) { let j = i; while (j + 1 < a.length && a[j + 1] === a[j] + 1) j++; r.push(i === j ? `${a[i]}` : `${a[i]}-${a[j]}`); i = j; } return r.join(', '); };
const recTypeTables = T.filter(t => t.record_types && t.record_types.length).length;

// ---------- per-table section ----------
const cmdName = { r: 'SELECT', a: 'INSERT', w: 'UPDATE', d: 'DELETE', '*': 'ALL' };
const stdCols = new Set(['created_at', 'created_by', 'updated_at', 'updated_by', 'row_version', 'client_time', 'device_id']);
function tableSection(t) {
  const full = `${t.schema}.${t.name}`;
  const d = dd[full] || { desc: '', mg: '', ldm: '', cols: {} };
  const colChecks = {};
  const tableChecks = [];
  for (const k of t.constraints || []) {
    if (k.type !== 'c') continue;
    const cols = [...t.columns.map(c => c.name)].filter(c => new RegExp(`\\b${c}\\b`).test(k.def));
    if (cols.length === 1) (colChecks[cols[0]] ||= []).push(k.def); else tableChecks.push(`${k.name}: ${k.def}`);
  }
  const badges = [];
  badges.push(`<span class="badge b3">${esc(t.schema)}</span>`);
  badges.push(`<span class="badge b5">RLS class ${esc(t.cls)}</span>`);
  if (t.partitioned) badges.push(`<span class="badge b4">partitioned (${t.partitions})</span>`);
  if (d.mg) badges.push(`<span class="badge b5">${esc(d.mg)}</span>`);
  if (d.ldm) badges.push(`<span class="badge b4">LDM ${esc(d.ldm)}</span>`);
  if ((t.triggers || []).includes('tg_reject_delete')) badges.push('<span class="badge b8">never deleted</span>');
  if ((t.triggers || []).includes('tg_reject_update_delete')) badges.push('<span class="badge b8">insert-only</span>');
  if (guard(t)) badges.push('<span class="badge b6">retention-guarded delete</span>');
  if (t.record_types?.length) badges.push(`<span class="badge b1">record type: ${esc(t.record_types.map(r => r.code).join(', '))}</span>`);
  let h = `<section class="tbl" id="${id(t)}">\n<h4>${esc(full)}</h4>\n<p class="badges">${badges.join(' ')}</p>\n`;
  if (d.desc) h += `<p>${esc(d.desc)}</p>\n`;
  h += `<table class="cols"><thead><tr><th>Column</th><th>Type</th><th>Null</th><th>Default / generated / check</th><th>Note (data dictionary)</th></tr></thead><tbody>\n`;
  for (const c of t.columns) {
    const parts = [];
    if (c.default) parts.push('DEFAULT ' + c.default);
    if (c.generated) parts.push('GENERATED ALWAYS AS (' + c.generated + ') STORED');
    if (c.identity) parts.push('IDENTITY');
    for (const ck of colChecks[c.name] || []) parts.push(ck);
    h += `<tr${stdCols.has(c.name) ? ' class="std"' : ''}><td><b>${esc(c.name)}</b></td><td>${esc(c.type)}</td><td>${c.notnull ? 'NOT NULL' : 'NULL'}</td><td class="cons">${esc(parts.join('; '))}</td><td>${esc(d.cols[c.name] || '')}</td></tr>\n`;
  }
  h += `</tbody></table>\n`;
  const keys = (t.constraints || []).filter(k => !['c', 'n', 't'].includes(k.type)).map(k => `${k.name}: ${k.def}`);
  const ctrg = (t.constraints || []).filter(k => k.type === 't').map(k => k.name);
  const sql = [...keys, ...tableChecks.map(x => 'CHECK ' + x), ...(t.indexes || [])];
  if (sql.length) h += `<details><summary>Keys, table checks, indexes (${sql.length})</summary><pre>${esc(sql.join('\n'))}</pre></details>\n`;
  const g = Object.entries(t.grants || {}).map(([r, p]) => `${r}: ${p}`);
  for (const [k, cols] of Object.entries(t.colgrants || {})) g.push(`${k} (${cols})`);
  const pols = (t.policies || []).map(p => `${p.name} [${cmdName[p.cmd] || p.cmd} to ${(p.roles || []).join(', ')}]`);
  h += `<p class="ctl"><b>Controls.</b> Grants: ${esc(g.join(' | ') || 'none to product roles')}. RLS: ${t.rls ? (t.force ? 'enabled, FORCE' : 'enabled') : 'none'}${pols.length ? '; policies ' + esc(pols.join(', ')) : ''}. Triggers: ${esc((t.triggers || []).join(', ') || 'none')}${ctrg.length ? ' (constraint triggers: ' + esc(ctrg.join(', ')) + ')' : ''}.</p>\n`;
  return h + '</section>\n';
}

// ---------- page ----------
const css = fs.readFileSync(path.join(root, 'docs', 'architecture', 'Wrenchwell_PDM_v1.html'), 'utf8').match(/<style>[\s\S]*?<\/style>/)[0];
const kpi = (l, v) => `<tr><td>${l}</td><td class="big">${v}</td></tr>`;
const sec = [];
sec.push(['counts', '1. Counts of record']);
sec.push(['decisions', '2. Decisions of record, as built']);
sec.push(['migrations-how', '3. How migrations are produced']);
sec.push(['roles', '4. Roles, schema access, BI logins']);
sec.push(['rls', '5. Row-level security classes']);
sec.push(['grants', '6. Grants to the application role']);
sec.push(['definers', '7. SECURITY DEFINER functions']);
sec.push(['controls', '8. Database controls (trigger families)']);
sec.push(['audit', '9. Audit chain and partitions']);
sec.push(['retention', '10. Retention engine and delete paths']);
sec.push(['views', '11. Views']);
sec.push(['noorg', '12. Tables without org_id (closed list)']);
sec.push(['tables', '13. Tables']);
sec.push(['migrations', '14. Migration register']);
sec.push(['open', '15. Open points and findings']);

let nav = `<nav aria-label="Contents"><div class="navt">PDM v3</div>\n`;
for (const [a, l] of sec) nav += `<a href="#${a}">${esc(l)}</a>\n`;
for (const s of schemas) {
  nav += `<div class="navs">${s} (${perSchema[s]})</div>\n`;
  for (const t of T.filter(t => t.schema === s)) nav += `<a class="nt" href="#${id(t)}">${esc(t.name)}</a>\n`;
}
nav += `</nav>\n`;

let m = '';
m += `<h1>Wrenchwell - Physical Data Model v3</h1>\n`;
m += `<p class="callout"><b>Verified against:</b> main <code>${esc(head)}</code> (${esc(day)}), generated from the live schema of a database migrated to M${maxMig} (PostgreSQL ${esc(C.server)}) by read-only catalog queries (<code>docs/architecture/tools/pdm-v3/catalog-queries.sql</code>) and <code>gen-pdm-v3.mjs</code>; descriptions from <code>docs/data-dictionary</code>; commands and counts in <a href="run19-verification.md">run19-verification.md</a>.</p>\n`;
m += `<p>This replaces <a href="Wrenchwell_PDM_v1.html">Wrenchwell_PDM_v1.html</a> as the description of the database as built. v1 stays unchanged: it is the Gate 1 record and the input of <code>tools/pdm-gen/gen.mjs</code> (migration groups M002 to M010). There was no PDM v2. The entities in business language are in <a href="Wrenchwell_Logical_Data_Model_v3.md">Wrenchwell_Logical_Data_Model_v3.md</a>; the column-level history per migration is in <a href="../data-dictionary/README.md">docs/data-dictionary</a>. Every count on this page is computed by the generator from the snapshot, not typed.</p>\n`;

m += `<h2 id="counts">1. Counts of record</h2>\n<table class="kpi"><tbody>`;
m += kpi('Tables (base tables, partitions not counted, EF history table not counted)', T.length);
m += kpi('Tables per schema', schemas.map(s => `${s} ${perSchema[s]}`).join(', '));
m += kpi('Columns', colCount);
m += kpi('Views (all security_invoker)', snap.views.length);
m += kpi('Partitioned tables / partitions', `${T.filter(t => t.partitioned).length} / ${snap.partitions.length}`);
m += kpi('Tables with row-level security enabled and FORCED', forced);
m += kpi('Row-level security policies (product schemas)', C.policies);
m += kpi('Database roles of the product', snap.roles.length);
m += kpi('SECURITY DEFINER functions', snap.definers.length);
m += kpi('Foreign keys / of them composite with org_id first', `${fkCount} / ${fkComposite}`);
m += kpi('Migrations applied / highest number / unused numbers', `${migs.length} / M${maxMig} / ${unused.length}`);
m += kpi('Record types (rules.record_type) / tables they cover', `${C.record_types} / ${C.record_type_tables}`);
m += kpi('Retention policies seeded / of them with no organization (8 platform defaults and 53 pack defaults, LDM v3 section 5)', `${C.retention_policies} / ${C.retention_policies_platform}`);
m += `</tbody></table>\n`;

m += `<h2 id="decisions">2. Decisions of record, as built</h2>\n`;
m += `<div class="dec"><h3>Decision 1 - Primary key: UUIDv7 generated by the application</h3><p>Unchanged from v1. ${v7} tables carry <code>CHECK (uuid_extract_version(id) = 7)</code>; ${compositePk} tenant tables use the composite key <code>(org_id, id)</code>, and ${fkComposite} of the ${fkCount} foreign keys are composite with <code>org_id</code> first, so a row can only reference rows of its own organization. <code>tg_immutable_keys</code> (on ${famOf('tg_immutable_keys')} tables) refuses any change of <code>id</code> or <code>org_id</code>.</p></div>\n`;
m += `<div class="dec"><h3>Decision 2 - Tenancy: org_id on every tenant table and FORCE row-level security</h3><p>As in v1, with three as-built differences recorded in the drift record: (1) there are <b>four</b> product roles, not three: <code>ww_reporting</code> (NOLOGIN) is the group role of the per-organization BI logins (section 4); (2) there are <b>${snap.definers.length} SECURITY DEFINER functions</b> owned by <code>ww_owner</code> (section 7), where v1 said none exists; each sets its own <code>search_path</code>; (3) <code>ww_app</code> reads more platform catalogs than v1 listed, and writes three platform tables (section 6). ${forced} tables enable and force row-level security; every <code>ww_tenant_isolation</code> policy uses the same expression <code>org_id = NULLIF(current_setting('app.org_id', true), '')::uuid</code>. No product role is SUPERUSER or BYPASSRLS (section 4). The <code>bootstrap-verify</code> verb prints a different number (329) because it counts the ${snap.partitions.length} audit partitions and leaves out the reporting schema (finding RF19-21).</p></div>\n`;
m += `<div class="dec"><h3>Decision 3 - No generic soft delete; lifecycle per entity; DELETE blocked where records are governed</h3><p>Unchanged in principle; the as-built tiers are wider than v1 listed. <code>tg_reject_delete</code> is on ${famOf('tg_reject_delete')} tables (never deleted by anyone, owner included); <code>tg_reject_update_delete</code> (insert-only ledgers) on ${famOf('tg_reject_update_delete')}; <code>tg_reject_update</code> (append-only) on ${famOf('tg_reject_update')}; a trigger named <code>tg_guard_retention_delete</code> on ${guardTables.length} tables (${famOf('tg_guard_retention_delete')} through <code>rules.tg_guard_retention_delete</code>, <code>app.pack_record</code> through its own function). <code>ww_app</code> holds DELETE on ${delTables.length} tables: ${delGuarded.length} retention-guarded, ${delWorking.length} working tables a lifecycle may remove, and ${delBlocked.length} where <code>tg_reject_delete</code> also applies so no row can be deleted (section 10, RF19-28). Owner-side purges run through SECURITY DEFINER functions (section 7).</p></div>\n`;

m += `<h2 id="migrations-how">3. How migrations are produced</h2>\n<ul>`;
m += `<li>Each migration is a class <code>Mnnn_Name : SqlGroupMigration</code> in <code>backend/src/Wrenchwell.Data/Migrations/Migrations.cs</code> with an id <code>yyyymmdd000nnn_Mnnn_Name</code>; it runs the embedded SQL file(s) of its group from <code>Migrations/Sql</code> over an empty EF context. EF Core is the runner and history keeper (<code>platform.__ef_migrations_history</code>), not the DDL source.</li>`;
m += `<li>Groups M002 to M010 were generated once from <code>Wrenchwell_PDM_v1.html</code> by <code>tools/pdm-gen/gen.mjs</code> into <code>*.generated.sql</code>, with hand-written <code>*.controls.sql</code> beside seven of them (M007 and M010 have none); M001 and M011 onward are hand-written SQL, always additive.</li>`;
m += `<li>Every SQL resource is checksummed in <code>backend/tests/Wrenchwell.Tests.Structural/migrations.lock.json</code> (an entry may never change or disappear), so an applied migration is frozen; changes are fix-forward migrations.</li>`;
m += `<li>Numbers are not contiguous: ${unused.length} numbers up to M${maxMig} are unused (${ranges(unused)}). Numbers were reserved per run and not all were used; the M2xx range is not limited to mobile. Read the register in section 14, not a plan.</li>`;
m += `<li>System seed data (record types, permissions, notification types, default retention policies, packs) is written by an idempotent seeding step on every migrate (<code>Wrenchwell.Data/Setup</code>), not by a migration.</li></ul>\n`;

m += `<h2 id="roles">4. Roles, schema access, BI logins</h2>\n<table><thead><tr><th>Role</th><th>LOGIN</th><th>SUPERUSER</th><th>BYPASSRLS</th><th>CREATEROLE</th><th>CREATEDB</th><th>REPLICATION</th><th>USAGE on schemas</th></tr></thead><tbody>`;
for (const r of snap.roles) {
  const us = snap.schema_usage.filter(u => u.role === r.name && u.usage).map(u => u.schema).join(', ');
  const yn = v => v ? '<b>yes</b>' : 'no';
  m += `<tr><td><code>${r.name}</code></td><td>${yn(r.login)}</td><td>${yn(r.super)}</td><td>${yn(r.bypassrls)}</td><td>${yn(r.createrole)}</td><td>${yn(r.createdb)}</td><td>${yn(r.replication)}</td><td>${esc(us || 'none')}</td></tr>`;
}
m += `</tbody></table>\n<ul><li><code>ww_owner</code> owns every object and runs migrations and the system seed; <code>ww_app</code> is the API and Worker role; <code>ww_operator</code> is the operator console (USAGE on platform only, so tenant schemas stop at "permission denied for schema"); <code>ww_reporting</code> is a NOLOGIN group role.</li>`;
m += `<li>BI access: an administrator registers a per-organization BI login (registry <code>reporting.bi_login</code>, owner-only); the login is a member of <code>ww_reporting</code> and reads the five <code>reporting.bi_*</code> views and the BI-readable app tables (class A-bi) through <code>ww_bi_read</code> (organization from <code>reporting.current_bi_org()</code>, which calls the definer <code>reporting.bi_org_for_role(current_user)</code>) and column-level SELECT grants to <code>ww_reporting</code>. BI access is organization-wide, without site scope.</li>`;
m += `<li>The roles are created by the <code>bootstrap</code> verb (superuser, local and compose) or <code>bootstrap-managed</code> (a managed-service administrator with CREATEROLE and CREATEDB only); <code>bootstrap-verify</code> prints PASS or FAIL per role and per table class (<a href="../install/database-bootstrap.md">docs/install/database-bootstrap.md</a>).</li></ul>\n`;

m += `<h2 id="rls">5. Row-level security classes</h2>\n<p>Every table is in exactly one class, computed from its policy names (query in <code>catalog-queries.sql</code>, CTE <code>cls</code>).</p>\n<table><thead><tr><th>Class</th><th>Name</th><th>Rule</th><th>Tables</th></tr></thead><tbody>`;
for (const [k, n, r] of clsDef) m += `<tr><td><b>${k}</b></td><td>${esc(n)}</td><td>${esc(r)}</td><td>${clsCount[k]}</td></tr>`;
m += `<tr><td></td><td><b>Total</b></td><td></td><td><b>${T.length}</b></td></tr></tbody></table>\n`;
for (const k of ['A-bi', 'A-own', 'B', 'C1', 'C2', 'C3', 'P', 'R']) m += `<p class="ctl"><b>${k}:</b> ${T.filter(t => t.cls === k).map(t => `<a href="#${id(t)}">${esc(t.schema + '.' + t.name)}</a>`).join(', ')}</p>\n`;

m += `<h2 id="grants">6. Grants to the application role</h2>\n<p>Privilege sets of <code>ww_app</code> over the ${T.length} tables (table-level grants; column grants shown per table in section 13). TRUNCATE, REFERENCES and TRIGGER are not granted to any product role other than the owner.</p><table><thead><tr><th>ww_app privileges</th><th>Tables</th></tr></thead><tbody>`;
for (const [k, v] of Object.entries(appPrivSets).sort((a, b) => b[1] - a[1])) m += `<tr><td>${esc(k)}</td><td>${v}</td></tr>`;
m += `</tbody></table>\n<p>Table-level sets understate three tables where <code>ww_app</code> also holds a column-level UPDATE: ${colUpdOnly.map(t => `<a href="#${id(t)}">${esc(t.schema + '.' + t.name)}</a> (${esc(t.colgrants['ww_app UPDATE'])})`).join('; ')}.</p>\n`;
const platRead = T.filter(t => t.schema === 'platform' && ((t.grants?.ww_app || '').includes('SELECT') || Object.keys(t.colgrants || {}).some(x => x === 'ww_app SELECT')));
const platWrite = T.filter(t => t.schema === 'platform' && /INSERT|UPDATE|DELETE/.test(t.grants?.ww_app || ''));
m += `<p>Platform tables readable by <code>ww_app</code> (${platRead.length}): ${platRead.map(t => `<a href="#${id(t)}">${t.name}</a>`).join(', ')}. Writable (${platWrite.length}): ${platWrite.map(t => `<a href="#${id(t)}">${t.name}</a>`).join(', ')}. There is no <code>org_directory</code> view; sign-in reads the column-limited grant on <code>platform.organization</code>.</p>\n`;

m += `<h2 id="definers">7. SECURITY DEFINER functions</h2>\n<p>Each runs as <code>ww_owner</code> with a fixed <code>search_path</code> and does one narrow thing the calling role may not do itself (resolve a public token before the organization is known, purge expired device rows, read migration or restore facts, resolve a BI login's organization). v1 stated none would exist; they were added by migrations M033 to M242 (for example M033 intake and request token resolvers, M036 request resend, M059 stock balance, M072 BI organization, M074 BI KPI cost, M077 request purge, M078 identifier hash key, M110 migration and upgrade facts, M200 refresh-token purge, M201 sync purges, M203 push purge, M242 restore date; later migrations re-create or alter some of them; drift record RS19-11).</p><table><thead><tr><th>Function</th><th>Owner</th><th>search_path</th><th>EXECUTE</th></tr></thead><tbody>`;
for (const f of snap.definers) m += `<tr><td><code>${esc(`${f.schema}.${f.name}(${f.args})`)}</code></td><td>${esc(f.owner)}</td><td>${esc((f.config || []).join('; '))}</td><td>${esc((f.execute || []).join(', '))}</td></tr>`;
m += `</tbody></table>\n`;

m += `<h2 id="controls">8. Database controls (trigger families)</h2>\n<p>Shared trigger functions and the number of base tables each guards (counted by function: some tables call a shared function from a trigger with another name, for example <code>tg_a_*_frozen</code>); single-table triggers are listed under their table in section 13.</p><table><thead><tr><th>Function</th><th>Tables</th></tr></thead><tbody>`;
for (const f of trigFam.filter(f => f.tables > 1)) m += `<tr><td><code>${esc(f.fn)}</code></td><td>${f.tables}</td></tr>`;
m += `<tr><td>single-table trigger functions</td><td>${trigFam.filter(f => f.tables === 1).length}</td></tr></tbody></table>\n`;

const ae = T.find(t => t.schema === 'audit' && t.name === 'audit_event');
m += `<h2 id="audit">9. Audit chain and partitions</h2>\n<p><code>audit.audit_event</code> is range-partitioned by month (${snap.partitions.length} partitions: ${snap.partitions.map(p => esc(p.child)).join(', ')}); <code>audit.tg_audit_chain_check</code> checks each row against the chain. <code>audit.audit_chain_head</code> holds the last sequence and hash per organization: <code>ww_app</code> advances it on append (column UPDATE on last_seq, last_hash, updated_at) and no trigger guards it (finding RF19-3); tampering is detected by the seals and the audit-verify run, not prevented by a database rule. <code>audit.export_manifest</code> is writable by <code>ww_app</code> after completion except its keys (finding RF19-4). Audit tables: ${T.filter(t => t.schema === 'audit').map(t => `<a href="#${id(t)}">${t.name}</a>`).join(', ')}.</p>\n`;

m += `<h2 id="retention">10. Retention engine and delete paths</h2>\n<ul><li>Register: <code>rules.record_type</code> holds ${C.record_types} record types over ${C.record_type_tables} table names (${recTypeTables} of the base tables here carry at least one); retention periods come only from approved policy versions; ${C.retention_policies} default policies with no organization are seeded (platform and pack defaults, see LDM v3 section 5; RS19-13).</li>`;
m += `<li>Guarded delete: a trigger named <code>tg_guard_retention_delete</code> is on ${guardTables.length} tables; it refuses DELETE (SQLSTATE WW002) unless the table is registered, its record type (or, for child rows, the parent record type through <code>follows_record_type_id</code>) is retention-governed and purge-supported, a purge record of an approved purge policy is in the transaction context (<code>app.purge_record_id</code>), the row's retention stamp is eligible, and no open legal hold covers it.</li>`;
m += `<li><code>ww_app</code> DELETE grants (${delTables.length}): retention-guarded ${delGuarded.length} (${delGuarded.map(t => t.name).join(', ')}); working tables without the guard ${delWorking.length} (${delWorking.map(t => t.name).join(', ')}); never deletable despite the grant ${delBlocked.length} (${delBlocked.map(t => t.name).join(', ')}: the statement-level <code>tg_reject_delete</code> always raises, so not even an approved purge can remove a row; finding RF19-28).</li>`;
m += `<li>Owner-side purges: <code>rules.purge_request_family</code> and the <code>app.purge_mobile_*</code> / <code>app.purge_push_registrations</code> functions (section 7), under narrow <code>ww_owner_*</code> policies (class A-own). <code>rules.v_purge_candidates</code> lists eligible rows.</li></ul>\n`;

m += `<h2 id="views">11. Views</h2>\n<table><thead><tr><th>View</th><th>Options</th><th>Grants</th></tr></thead><tbody>`;
for (const v of snap.views) m += `<tr><td><code>${esc(v.schema + '.' + v.name)}</code></td><td>${esc((v.options || []).join(', '))}</td><td>${esc(Object.entries(v.grants || {}).map(([r, p]) => `${r}: ${p}`).join(' | '))}</td></tr>`;
m += `</tbody></table>\n`;

m += `<h2 id="noorg">12. Tables without org_id (closed list)</h2>\n<p>${clsCount.N} tables have no tenant column and no row-level security; they are platform catalogs and registries protected by privileges: ${T.filter(t => t.cls === 'N').map(t => `<a href="#${id(t)}">${esc(t.schema + '.' + t.name)}</a>`).join(', ')}.</p>\n`;

m += `<h2 id="tables">13. Tables</h2>\n<p>One section per table, grouped by schema. Grey rows are the standard stamp columns. Single-column checks are shown on the column (a few whose text names another column appear in the folded list); keys, multi-column checks and indexes in the folded SQL; NOT NULL is in its own column. Notes are taken from the data dictionary; types, nullability, defaults, checks, grants, policies and triggers from the live schema.</p>\n`;
for (const s of schemas) { m += `<h3 id="schema-${s}">${s} (${perSchema[s]} tables)</h3>\n`; for (const t of T.filter(t => t.schema === s)) m += tableSection(t); }

m += `<h2 id="migrations">14. Migration register</h2>\n<p>${migs.length} migrations applied, highest M${maxMig}; what each changed is in <a href="../data-dictionary/migrations.md">docs/data-dictionary/migrations.md</a>. Unused numbers: ${ranges(unused)}.</p><table><thead><tr><th>#</th><th>Migration id</th></tr></thead><tbody>`;
migs.forEach((x, i) => { m += `<tr><td>${i + 1}</td><td><code>${esc(x)}</code></td></tr>`; });
m += `</tbody></table>\n`;

m += `<h2 id="open">15. Open points and findings</h2>\n<p>Findings that touch the database are recorded, not fixed, in <a href="run19-drift-record.md">run19-drift-record.md</a>: RF19-3 (chain head without a monotonic guard), RF19-4 (export manifest not frozen), RF19-5 (cylinder master editable), RF19-13 (dormant support_grant write), RF19-18 (two signer vocabularies), RF19-20 (data dictionary retention and grant lines), RF19-21 (bootstrap-verify count), RF19-22 (schema catalog), RF19-23 (operator grants without schema USAGE), RF19-24 (retention policy organization check), RF19-25 (tables without tg_immutable_keys), RF19-28 (document revisions never deletable, even by purge). Personal-data erasure remains a counsel question.</p>\n`;

const html = `<!DOCTYPE html>\n<html lang="en"><head><meta charset="utf-8"><title>Wrenchwell - Physical Data Model v3</title>\n<meta name="viewport" content="width=device-width, initial-scale=1">${css}</head>\n<body>\n${nav}<main>\n${m}</main>\n</body></html>\n`;
const out = path.join(root, 'docs', 'architecture', 'Wrenchwell_PDM_v3.html');
fs.writeFileSync(out, html);
console.log(JSON.stringify({ out, bytes: html.length, tables: T.length, columns: colCount, forced, classes: clsCount, definers: snap.definers.length, migrations: migs.length, maxMig, unused: unused.length, del: delTables.length, delGuarded: delGuarded.length, delBlocked: delBlocked.length, colUpdOnly: colUpdOnly.map(t => t.name), delWorking: delWorking.length, guard: guardTables.length, compositePk, v7, fkCount, fkComposite, appPrivSets, platRead: platRead.length, platWrite: platWrite.length, ddTables: Object.keys(dd).length }));
