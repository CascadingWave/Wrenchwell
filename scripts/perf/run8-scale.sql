-- Run 8 MR8-27: verification of the generated performance set (read-only apart from ANALYZE; not a migration, not shipped).
-- Run by scripts/perf/run8-scale.ps1 after `Wrenchwell.Tools seed-perf` (or alone with -VerifyOnly), as the database
-- superuser through psql inside the PostgreSQL container. Variables: org_code (the perf organization), tech_email.
-- 1. every PF8-tagged row per organization over ALL organizations (the superuser bypasses row-level security on purpose,
--    so a tagged row anywhere else would show): only the perf organization may appear;
-- 2. the perf technician's download scope as the volume assumptions name it;
-- 3. the database floor negative control as the application role ww_app: another organization's tenant context sees 0
--    of the PF8 rows, the perf organization's context sees them;
-- 4. ANALYZE of the tables the manifest and change feed read, so the plans of run8-explain.sql use fresh statistics.
\set ON_ERROR_STOP 1
\pset footer off
SELECT id AS org_id FROM platform.organization WHERE code = :'org_code' \gset
SELECT id AS other_org_id FROM platform.organization WHERE code <> :'org_code' ORDER BY code LIMIT 1 \gset
SELECT u.id AS tech_id FROM app.app_user u WHERE u.org_id = :'org_id' AND lower(u.email) = lower(:'tech_email') \gset

\echo '== 1. PF8-tagged rows per organization (expect the perf organization only)'
SELECT o.code AS org, 'app.asset' AS tbl, count(*) AS n FROM app.asset a JOIN platform.organization o ON o.id = a.org_id WHERE a.tag LIKE 'PF8-A-%' GROUP BY o.code
UNION ALL
SELECT o.code, 'app.part', count(*) FROM app.part p JOIN platform.organization o ON o.id = p.org_id WHERE p.part_number LIKE 'PF8-P-%' GROUP BY o.code
UNION ALL
SELECT o.code, 'app.stock_location (storerooms)', count(*) FROM app.stock_location l JOIN platform.organization o ON o.id = l.org_id
 WHERE l.kind = 'storeroom' AND l.code LIKE 'PF8-S%' GROUP BY o.code
UNION ALL
SELECT o.code, 'app.work_order', count(*) FROM app.work_order w JOIN platform.organization o ON o.id = w.org_id WHERE w.title LIKE 'PF8 perf job %' GROUP BY o.code
UNION ALL
SELECT o.code, 'app.mobile_device', count(*) FROM app.mobile_device d JOIN platform.organization o ON o.id = d.org_id WHERE d.device_name LIKE 'PF8 device %' GROUP BY o.code
ORDER BY 2, 1;

\echo '== 2. the perf technician''s scope (targets: 200 assigned open orders, 300 assets, 25000 parts in the user''s storerooms, 500 devices)'
SELECT 'open work orders actively assigned to the technician' AS what, count(DISTINCT w.id) AS n
  FROM app.work_order w JOIN app.work_order_assignment a ON a.org_id = w.org_id AND a.work_order_id = w.id
 WHERE w.org_id = :'org_id' AND a.state = 'active' AND a.assignee_user_id = :'tech_id'
   AND w.status IN ('approved', 'planned', 'scheduled', 'in_progress', 'on_hold')
UNION ALL
SELECT 'catalogue part lines on those orders', count(*) FROM app.work_order_part_line l
 WHERE l.org_id = :'org_id' AND l.work_order_id IN (SELECT a.work_order_id FROM app.work_order_assignment a
                                                     WHERE a.org_id = :'org_id' AND a.state = 'active' AND a.assignee_user_id = :'tech_id')
UNION ALL
SELECT 'assets (all of the organization; the technician holds assets.view at every site)', count(*) FROM app.asset WHERE org_id = :'org_id'
UNION ALL
SELECT 'distinct parts with a balance in the PF8 storerooms', count(DISTINCT b.part_id)
  FROM app.stock_balance b JOIN app.stock_location bin ON bin.org_id = b.org_id AND bin.id = b.bin_id
  JOIN app.stock_location room ON room.org_id = bin.org_id AND room.id = bin.parent_id
 WHERE b.org_id = :'org_id' AND room.code LIKE 'PF8-S%'
UNION ALL
SELECT 'stock balance rows in the PF8 storerooms', count(*)
  FROM app.stock_balance b JOIN app.stock_location bin ON bin.org_id = b.org_id AND bin.id = b.bin_id
  JOIN app.stock_location room ON room.org_id = bin.org_id AND room.id = bin.parent_id
 WHERE b.org_id = :'org_id' AND room.code LIKE 'PF8-S%'
UNION ALL
SELECT 'registered devices (organization)', count(*) FROM app.mobile_device WHERE org_id = :'org_id'
UNION ALL
SELECT 'idempotency keys of the technician (2000 queued ops are posted by run8-measure)', count(*) FROM app.idempotency_key
 WHERE org_id = :'org_id' AND principal_id = :'tech_id';

\echo '== 3. database floor negative control as ww_app (another organization''s context, then the perf organization''s)'
SET ROLE ww_app;
SELECT set_config('app.org_id', :'other_org_id', false) IS NOT NULL AS other_context;
SELECT 'other organization context' AS context,
       (SELECT count(*) FROM app.asset WHERE tag LIKE 'PF8-A-%') AS assets,
       (SELECT count(*) FROM app.part WHERE part_number LIKE 'PF8-P-%') AS parts,
       (SELECT count(*) FROM app.work_order WHERE title LIKE 'PF8 perf job %') AS work_orders,
       (SELECT count(*) FROM app.mobile_device WHERE device_name LIKE 'PF8 device %') AS devices;
SELECT set_config('app.org_id', :'org_id', false) IS NOT NULL AS perf_context;
SELECT 'perf organization context' AS context,
       (SELECT count(*) FROM app.asset WHERE tag LIKE 'PF8-A-%') AS assets,
       (SELECT count(*) FROM app.part WHERE part_number LIKE 'PF8-P-%') AS parts,
       (SELECT count(*) FROM app.work_order WHERE title LIKE 'PF8 perf job %') AS work_orders,
       (SELECT count(*) FROM app.mobile_device WHERE device_name LIKE 'PF8 device %') AS devices;
SELECT set_config('app.org_id', '', false) IS NOT NULL AS cleared;
RESET ROLE;

\echo '== 4. ANALYZE'
ANALYZE app.work_order, app.work_order_assignment, app.work_order_part_line, app.work_order_asset, app.work_order_step,
        app.asset, app.location_node, app.location_closure, app.part, app.part_attachment, app.stock_balance, app.stock_location,
        app.mobile_device, app.mobile_sync_state, app.idempotency_key, app.team_member, app.offline_document_mark, app.document,
        app.count_sheet, app.meter, app.meter_reading, app.time_entry, app.work_order_attachment;
\echo 'verification done'
