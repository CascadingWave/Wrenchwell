-- Run 8 MR8-27-AC3: EXPLAIN (ANALYZE, BUFFERS) of the queries the mobile manifest and change feed issue for the perf
-- technician (read-only; not a migration, not shipped). Run by scripts/perf/run8-measure.mjs through psql inside the
-- PostgreSQL container as the database superuser, which then takes the APPLICATION role (SET ROLE ww_app) and the perf
-- organization's tenant context (app.org_id), so row-level security shapes the plans exactly as for the API.
-- The SQL is the hand-written EQUIVALENT of the EF Core LINQ in MobileSyncService.ManifestAsync / MobileSyncFeed (the
-- tenant query filter adds org_id = <org> on every set; id lists are passed as one array parameter, as EF does); the
-- work order stamp aggregate is MobileSyncFeed.WorkOrderStampsAsync verbatim. Each query is preceded by a marker line
-- "@@Q <name>" so the caller can split the JSON plans. Variables: org_code, tech_email.
\set ON_ERROR_STOP 1
\pset footer off
SELECT id AS org_id FROM platform.organization WHERE code = :'org_code' \gset
SELECT u.id AS tech_id FROM app.app_user u WHERE u.org_id = :'org_id' AND lower(u.email) = lower(:'tech_email') \gset
SET ROLE ww_app;
SELECT set_config('app.org_id', :'org_id', false) IS NOT NULL AS ctx \gset

-- the parameter arrays EF would bind (computed once, outside the measured statements)
SELECT coalesce(array_agg(m.team_id)::text, '{}') AS team_ids FROM app.team_member m
 WHERE m.org_id = :'org_id' AND m.user_id = :'tech_id' AND (m.left_on IS NULL OR m.left_on > current_date) \gset
SELECT coalesce(array_agg(w.id)::text, '{}') AS wo_ids FROM app.work_order w
 WHERE w.org_id = :'org_id' AND w.status IN ('approved', 'planned', 'scheduled', 'in_progress', 'on_hold')
   AND EXISTS (SELECT 1 FROM app.work_order_assignment a WHERE a.org_id = w.org_id AND a.work_order_id = w.id AND a.state = 'active'
               AND (a.assignee_user_id = :'tech_id' OR a.assignee_team_id = ANY(:'team_ids'::uuid[]))) \gset
SELECT coalesce(array_agg(DISTINCT l.part_id)::text, '{}') AS part_ids FROM app.work_order_part_line l
 WHERE l.org_id = :'org_id' AND l.work_order_id = ANY(:'wo_ids'::uuid[]) AND l.part_id IS NOT NULL \gset
SELECT coalesce(array_agg(k.idempotency_key)::text, '{}') AS op_keys FROM (SELECT idempotency_key FROM app.idempotency_key
 WHERE org_id = :'org_id' AND principal_id = :'tech_id' ORDER BY created_at DESC LIMIT 500) k \gset
SELECT coalesce((SELECT id::text FROM app.stock_location WHERE org_id = :'org_id' AND kind = 'storeroom' AND code LIKE 'PF8-S%' ORDER BY code LIMIT 1),
                '00000000-0000-0000-0000-000000000000') AS room_id \gset
SELECT coalesce((SELECT id::text FROM app.mobile_device WHERE org_id = :'org_id' AND registered_by_user_id = :'tech_id' ORDER BY created_at DESC LIMIT 1),
                '00000000-0000-0000-0000-000000000000') AS device_id \gset

\echo '@@Q manifest.team_members (ScopedOrdersAsync: the caller''s crews today)'
EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON)
SELECT DISTINCT m.team_id FROM app.team_member m
 WHERE m.org_id = :'org_id' AND m.user_id = :'tech_id' AND (m.left_on IS NULL OR m.left_on > current_date);

\echo '@@Q manifest.scoped_orders (ScopedOrdersAsync: open orders actively assigned to the caller or a crew)'
EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON)
SELECT w.* FROM app.work_order w
 WHERE w.org_id = :'org_id' AND w.status IN ('approved', 'planned', 'scheduled', 'in_progress', 'on_hold')
   AND EXISTS (SELECT 1 FROM app.work_order_assignment a WHERE a.org_id = :'org_id' AND a.work_order_id = w.id AND a.state = 'active'
               AND (a.assignee_user_id = :'tech_id' OR (a.assignee_team_id IS NOT NULL AND a.assignee_team_id = ANY(:'team_ids'::uuid[]))));

\echo '@@Q manifest.offline_marks (live document marks joined to their documents)'
EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON)
SELECT d.id, d.title, d.asset_id, coalesce(d.current_revision_no, 0) FROM app.offline_document_mark m
  JOIN app.document d ON d.org_id = :'org_id' AND d.id = m.document_id
 WHERE m.org_id = :'org_id' AND m.retired_at IS NULL AND m.document_id IS NOT NULL;

\echo '@@Q manifest.part_lines (catalogue parts on the downloaded orders)'
EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON)
SELECT DISTINCT l.part_id FROM app.work_order_part_line l
 WHERE l.org_id = :'org_id' AND l.work_order_id = ANY(:'wo_ids'::uuid[]) AND l.part_id IS NOT NULL;

\echo '@@Q manifest.sds_attachments (SDS of those parts)'
EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON)
SELECT a.id, a.part_id FROM app.part_attachment a
 WHERE a.org_id = :'org_id' AND a.kind = 'sds' AND a.removed_at IS NULL AND a.superseded_at IS NULL AND a.part_id = ANY(:'part_ids'::uuid[]);

\echo '@@Q manifest.marked_part_attachments (live marks on part attachments)'
EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON)
SELECT a.id, a.part_id FROM app.offline_document_mark m
  JOIN app.part_attachment a ON a.org_id = :'org_id' AND a.id = m.part_attachment_id
 WHERE m.org_id = :'org_id' AND m.retired_at IS NULL AND m.part_attachment_id IS NOT NULL;

\echo '@@Q manifest.order_asset_lines (AssetsInScopeAsync: assets on the caller''s orders)'
EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON)
SELECT DISTINCT l.asset_id FROM app.work_order_asset l WHERE l.org_id = :'org_id' AND l.work_order_id = ANY(:'wo_ids'::uuid[]);

\echo '@@Q manifest.assets_in_scope (AssetsInScopeAsync: assets under a site root the caller may view; all sites for this caller)'
EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON)
SELECT a.id, a.row_version, a.updated_at, a.short_code, a.tag, a.name, n.id AS site_id, a.location_id, a.status
  FROM app.asset a
  JOIN app.location_closure c ON c.org_id = :'org_id' AND c.descendant_id = a.location_id
  JOIN app.location_node n ON n.org_id = :'org_id' AND n.id = c.ancestor_id
 WHERE a.org_id = :'org_id' AND n.is_root;

\echo '@@Q manifest.count_sheets (CountSheetsAsync; served only to an inventory.count holder - the technician has none, so the API skips it)'
EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON)
SELECT x.* FROM app.count_sheet x
 WHERE x.org_id = :'org_id' AND x.state <> 'planned'
   AND (x.state IN ('in_progress', 'submitted', 'rejected') OR x.updated_at >= now() - interval '7 days');

\echo '@@Q changes.work_order_stamps (MobileSyncFeed.WorkOrderStampsAsync, verbatim, over the scoped orders)'
EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON)
SELECT x.wo AS "Id", sum(x.rv)::bigint AS "Version", max(x.ts) AS "UpdatedAt" FROM (
    SELECT w.id AS wo, w.row_version AS rv, w.updated_at AS ts FROM app.work_order w WHERE w.id = ANY(:'wo_ids'::uuid[])
    UNION ALL SELECT s.work_order_id, s.row_version, s.updated_at FROM app.work_order_step s WHERE s.work_order_id = ANY(:'wo_ids'::uuid[])
    UNION ALL SELECT i.work_order_id, i.row_version, i.updated_at FROM app.work_order_safety_item i WHERE i.work_order_id = ANY(:'wo_ids'::uuid[])
    UNION ALL SELECT k.work_order_id, k.row_version, k.updated_at FROM app.work_order_safety_ack k WHERE k.work_order_id = ANY(:'wo_ids'::uuid[])
    UNION ALL SELECT p.work_order_id, p.row_version, p.updated_at FROM app.work_order_permit p WHERE p.work_order_id = ANY(:'wo_ids'::uuid[])
    UNION ALL SELECT l.work_order_id, l.row_version, l.updated_at FROM app.work_order_part_line l WHERE l.work_order_id = ANY(:'wo_ids'::uuid[])
    UNION ALL SELECT a.work_order_id, a.row_version, a.updated_at FROM app.work_order_asset a WHERE a.work_order_id = ANY(:'wo_ids'::uuid[])
    UNION ALL SELECT a.work_order_id, m.row_version, m.updated_at FROM app.work_order_asset a
        JOIN app.meter m ON m.org_id = a.org_id AND m.asset_id = a.asset_id WHERE a.work_order_id = ANY(:'wo_ids'::uuid[])
    UNION ALL SELECT t.work_order_id, t.row_version, t.updated_at FROM app.time_entry t WHERE t.work_order_id = ANY(:'wo_ids'::uuid[])
    UNION ALL SELECT f.work_order_id, f.row_version, f.updated_at FROM app.work_order_attachment f WHERE f.work_order_id = ANY(:'wo_ids'::uuid[])
    UNION ALL SELECT a.work_order_id, r.row_version, r.updated_at FROM app.work_order_asset a
        JOIN app.meter m ON m.org_id = a.org_id AND m.asset_id = a.asset_id
        JOIN app.meter_reading r ON r.org_id = m.org_id AND r.meter_id = m.id WHERE a.work_order_id = ANY(:'wo_ids'::uuid[])
    UNION ALL SELECT w.id, s.row_version, s.updated_at FROM app.work_order w
        JOIN app.site s ON s.org_id = w.org_id AND s.id = w.site_id WHERE w.id = ANY(:'wo_ids'::uuid[])
    UNION ALL SELECT d.wo, d.rv, d.ts FROM (SELECT DISTINCT t.work_order_id AS wo, u.id AS uid, u.row_version AS rv, u.updated_at AS ts
        FROM app.time_entry t JOIN app.app_user u ON u.org_id = t.org_id AND u.id = t.entered_by WHERE t.work_order_id = ANY(:'wo_ids'::uuid[])) d
) x GROUP BY x.wo;

\echo '@@Q changes.sync_state (UpsertStateAsync: the device''s cursor row per collection)'
EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON)
SELECT s.* FROM app.mobile_sync_state s WHERE s.org_id = :'org_id' AND s.device_id = :'device_id' AND s.collection = 'work_order';

\echo '@@Q catalogue.stocked_parts (CatalogueAsync: on-hand per part of one PF8 storeroom)'
EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON)
SELECT b.part_id, sum(b.on_hand) FROM app.stock_balance b
  JOIN app.stock_location bin ON bin.org_id = :'org_id' AND bin.id = b.bin_id
 WHERE b.org_id = :'org_id' AND bin.parent_id = :'room_id'
 GROUP BY b.part_id;

\echo '@@Q reconcile.idempotency_keys (ReconcileAsync: 500 of the caller''s op ids)'
EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON)
SELECT k.idempotency_key FROM app.idempotency_key k
 WHERE k.org_id = :'org_id' AND k.principal_id = :'tech_id' AND k.idempotency_key = ANY(:'op_keys'::text[]) AND k.completed_at IS NOT NULL;

\echo '@@END'
SELECT set_config('app.org_id', '', false) IS NOT NULL AS cleared \gset
RESET ROLE;
