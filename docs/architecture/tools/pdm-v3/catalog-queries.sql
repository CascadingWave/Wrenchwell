-- Wrenchwell PDM v3 catalog snapshot (Run 19, F2044). READ-ONLY: SELECTs only (catalog views and functions), no data rows except
-- rules.record_type (the platform record-type register), the rows of platform.__ef_migrations_history (migration ids)
-- and rules.retention_policy counts. No DML, no DDL.
-- Run (from the repository root, Git Bash):
--   docker exec -i wrenchwell-pg18 psql -U postgres -d <database> -tA -v ON_ERROR_STOP=1 -f - \
--     < docs/architecture/tools/pdm-v3/catalog-queries.sql > <snapshot.json>
--   node docs/architecture/tools/pdm-v3/gen-pdm-v3.mjs <snapshot.json> <head sha> <date>
-- Output: one JSON document on one line.
WITH
sch AS (SELECT unnest(ARRAY['platform','app','audit','rules','reporting']) AS s),
rel AS (
  SELECT c.oid, n.nspname AS schema, c.relname AS name, c.relkind, c.relrowsecurity AS rls, c.relforcerowsecurity AS force
  FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
  WHERE n.nspname IN (SELECT s FROM sch) AND c.relkind IN ('r','p') AND NOT c.relispartition
    AND c.relname <> '__ef_migrations_history'),
pol AS (SELECT polrelid, array_agg(polname::text ORDER BY polname) AS pols FROM pg_policy GROUP BY polrelid),
cls AS (
  SELECT r.oid, CASE
    WHEN NOT r.rls THEN 'N' WHEN 'ww_dual_read' = ANY(p.pols) THEN 'B'
    WHEN 'ww_person_isolation' = ANY(p.pols) THEN 'P' WHEN 'ww_owner_registry' = ANY(p.pols) THEN 'R'
    WHEN NOT ('ww_tenant_isolation' = ANY(p.pols)) THEN 'C3' WHEN 'ww_operator_all' = ANY(p.pols) THEN 'C1'
    WHEN 'ww_operator_read' = ANY(p.pols) THEN 'C2' WHEN 'ww_bi_read' = ANY(p.pols) THEN 'A-bi'
    WHEN EXISTS (SELECT 1 FROM unnest(p.pols) x WHERE x LIKE 'ww_owner%') THEN 'A-own'
    WHEN p.pols = ARRAY['ww_tenant_isolation'] THEN 'A' ELSE 'other' END AS cls
  FROM rel r LEFT JOIN pol p ON p.polrelid = r.oid),
tables AS (
  SELECT json_agg(json_build_object(
    'schema', r.schema, 'name', r.name, 'partitioned', r.relkind = 'p', 'rls', r.rls, 'force', r.force,
    'cls', (SELECT cls FROM cls WHERE cls.oid = r.oid),
    'partitions', (SELECT count(*) FROM pg_inherits i WHERE i.inhparent = r.oid),
    'columns', (SELECT json_agg(json_build_object(
        'name', a.attname, 'type', format_type(a.atttypid, a.atttypmod), 'notnull', a.attnotnull,
        'default', CASE WHEN a.attgenerated = '' THEN pg_get_expr(d.adbin, d.adrelid) END,
        'generated', CASE WHEN a.attgenerated <> '' THEN pg_get_expr(d.adbin, d.adrelid) END,
        'identity', NULLIF(a.attidentity, '')) ORDER BY a.attnum)
      FROM pg_attribute a LEFT JOIN pg_attrdef d ON d.adrelid = a.attrelid AND d.adnum = a.attnum
      WHERE a.attrelid = r.oid AND a.attnum > 0 AND NOT a.attisdropped),
    'constraints', (SELECT json_agg(json_build_object('name', k.conname, 'type', k.contype, 'def', pg_get_constraintdef(k.oid)) ORDER BY k.contype, k.conname)
      FROM pg_constraint k WHERE k.conrelid = r.oid),
    'indexes', (SELECT json_agg(pg_get_indexdef(x.indexrelid) ORDER BY ic.relname)
      FROM pg_index x JOIN pg_class ic ON ic.oid = x.indexrelid
      WHERE x.indrelid = r.oid AND NOT EXISTS (SELECT 1 FROM pg_constraint k WHERE k.conindid = x.indexrelid AND k.conrelid = r.oid)),
    'policies', (SELECT json_agg(json_build_object('name', p.polname, 'cmd', p.polcmd, 'permissive', p.polpermissive,
        'roles', (SELECT array_agg(CASE WHEN ro = 0 THEN 'public' ELSE pg_get_userbyid(ro) END) FROM unnest(p.polroles) ro),
        'using', pg_get_expr(p.polqual, p.polrelid), 'check', pg_get_expr(p.polwithcheck, p.polrelid)) ORDER BY p.polname)
      FROM pg_policy p WHERE p.polrelid = r.oid),
    'triggers', (SELECT json_agg(t.tgname::text ORDER BY t.tgname) FROM pg_trigger t WHERE t.tgrelid = r.oid AND NOT t.tgisinternal),
    'grants', (SELECT json_object_agg(g.grantee, g.privs) FROM (
        SELECT grantee, string_agg(privilege_type, ', ' ORDER BY privilege_type) AS privs
        FROM information_schema.role_table_grants WHERE table_schema = r.schema AND table_name = r.name AND grantee LIKE 'ww\_%' GROUP BY grantee) g),
    'colgrants', (SELECT json_object_agg(g.k, g.cols) FROM (
        SELECT cp.grantee || ' ' || cp.privilege_type AS k, string_agg(cp.column_name, ', ' ORDER BY cp.column_name) AS cols
        FROM information_schema.column_privileges cp
        WHERE cp.table_schema = r.schema AND cp.table_name = r.name AND cp.grantee LIKE 'ww\_%'
          AND NOT EXISTS (SELECT 1 FROM information_schema.role_table_grants tg WHERE tg.table_schema = r.schema AND tg.table_name = r.name
                          AND tg.grantee = cp.grantee AND tg.privilege_type = cp.privilege_type)
        GROUP BY cp.grantee, cp.privilege_type) g),
    'record_types', (SELECT json_agg(json_build_object('code', rt.code, 'module', rt.owning_module, 'governed', rt.retention_governed,
        'purge', rt.purge_supported, 'regulated', rt.regulated, 'pack', rt.pack_code) ORDER BY rt.code)
      FROM rules.record_type rt WHERE rt.table_name IN (r.name, r.schema || '.' || r.name))
  ) ORDER BY r.schema, r.name) AS j FROM rel r),
views AS (
  SELECT json_agg(json_build_object('schema', n.nspname, 'name', c.relname, 'options', c.reloptions,
    'grants', (SELECT json_object_agg(g.grantee, g.privs) FROM (SELECT grantee, string_agg(privilege_type, ', ' ORDER BY privilege_type) privs
       FROM information_schema.role_table_grants WHERE table_schema = n.nspname AND table_name = c.relname AND grantee LIKE 'ww\_%' GROUP BY grantee) g))
    ORDER BY n.nspname, c.relname) AS j
  FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE c.relkind = 'v' AND n.nspname IN (SELECT s FROM sch)),
roles AS (
  SELECT json_agg(json_build_object('name', rolname, 'login', rolcanlogin, 'super', rolsuper, 'bypassrls', rolbypassrls,
    'createrole', rolcreaterole, 'createdb', rolcreatedb, 'replication', rolreplication, 'inherit', rolinherit) ORDER BY rolname) AS j
  FROM pg_roles WHERE rolname IN ('ww_owner','ww_app','ww_operator','ww_reporting')),
schemausage AS (
  SELECT json_agg(json_build_object('schema', s, 'role', ro, 'usage', has_schema_privilege(ro, s, 'USAGE')) ORDER BY s, ro) AS j
  FROM sch CROSS JOIN unnest(ARRAY['ww_owner','ww_app','ww_operator','ww_reporting']) ro),
definers AS (
  SELECT json_agg(json_build_object('schema', n.nspname, 'name', p.proname, 'args', pg_get_function_identity_arguments(p.oid),
    'owner', pg_get_userbyid(p.proowner), 'config', p.proconfig,
    'execute', (SELECT array_agg(r.rolname ORDER BY r.rolname) FROM pg_roles r WHERE r.rolname LIKE 'ww\_%' AND has_function_privilege(r.oid, p.oid, 'EXECUTE')))
    ORDER BY n.nspname, p.proname) AS j
  FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace WHERE p.prosecdef AND n.nspname IN (SELECT s FROM sch)),
trigfam AS (
  SELECT json_agg(json_build_object('fn', fn, 'tables', cnt) ORDER BY cnt DESC, fn) AS j FROM (
    SELECT pn.nspname || '.' || p.proname AS fn, count(DISTINCT t.tgrelid) AS cnt
    FROM pg_trigger t JOIN pg_proc p ON p.oid = t.tgfoid JOIN pg_namespace pn ON pn.oid = p.pronamespace
    JOIN pg_class c ON c.oid = t.tgrelid JOIN pg_namespace n ON n.oid = c.relnamespace
    WHERE NOT t.tgisinternal AND NOT c.relispartition AND n.nspname IN (SELECT s FROM sch) GROUP BY 1) f),
parts AS (
  SELECT json_agg(json_build_object('parent', pn.nspname || '.' || p.relname, 'child', c.relname, 'bound', pg_get_expr(c.relpartbound, c.oid)) ORDER BY c.relname) AS j
  FROM pg_inherits i JOIN pg_class c ON c.oid = i.inhrelid JOIN pg_class p ON p.oid = i.inhparent JOIN pg_namespace pn ON pn.oid = p.relnamespace
  WHERE c.relkind IN ('r','p')),
migs AS (SELECT json_agg("MigrationId" ORDER BY "MigrationId") AS j FROM platform.__ef_migrations_history),
rtcount AS (SELECT json_build_object('record_types', (SELECT count(*) FROM rules.record_type),
  'record_type_tables', (SELECT count(DISTINCT table_name) FROM rules.record_type),
  'retention_policies', (SELECT count(*) FROM rules.retention_policy),
  'retention_policies_platform', (SELECT count(*) FROM rules.retention_policy WHERE org_id IS NULL),
  'policies', (SELECT count(*) FROM pg_policies WHERE schemaname IN (SELECT s FROM sch)),
  'server', current_setting('server_version')) AS j)
SELECT json_build_object('tables', (SELECT j FROM tables), 'views', (SELECT j FROM views), 'roles', (SELECT j FROM roles),
  'schema_usage', (SELECT j FROM schemausage), 'definers', (SELECT j FROM definers), 'trigger_families', (SELECT j FROM trigfam),
  'partitions', (SELECT j FROM parts), 'migrations', (SELECT j FROM migs), 'counts', (SELECT j FROM rtcount));
