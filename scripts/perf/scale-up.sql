-- Run 7 REL-R7-1: the larger generated set for the performance pass (not shipped in the product, not a migration).
-- Multiplies the rows of ONE organization (psql variable org_code, the harness organization acme) by INSERT ... SELECT
-- copies: assets x af, work orders x wf (with their asset lines while the order is open), stock ledger rows x lf.
-- Every copy gets a new uuidv7() id and a suffixed business key (marker "-PFnn" on codes, numbers and tags,
-- ":pfnn" on ledger idempotency keys), so the generated rows are recognisable and never collide with numbering.
-- Run by scripts/perf/scale-up.ps1 as the database superuser inside the PostgreSQL container (the scripts/ops host mode).
-- One transaction: any failure rolls everything back. Rows are never deleted afterwards (tg_reject_delete): the set is
-- permanent in the database it is run against, so run it only on a run-scoped dev database.
\set ON_ERROR_STOP 1
BEGIN;
SET LOCAL statement_timeout = '15min';
SELECT set_config('ww.org_code', :'org_code', true), set_config('ww.af', :'af', true), set_config('ww.wf', :'wf', true),
       set_config('ww.lf', :'lf', true);
-- the tenant context: the balance projection trigger (SECURITY DEFINER, owner policy ww_owner_balance) reads app.org_id
SELECT set_config('app.org_id', (SELECT id::text FROM platform.organization WHERE code = :'org_code'), true) AS org_context;

-- copy helper: INSERT every non-generated column of src, with per-column expressions over t (the source row) and
-- m (the map row: orig_id, new_id, k); rows come from the map table, joined on t.id = m.orig_id.
CREATE FUNCTION pg_temp.ww_copy(src regclass, map regclass, overrides jsonb, order_sql text DEFAULT NULL)
RETURNS bigint LANGUAGE plpgsql AS $f$
DECLARE cols text; exprs text; n bigint;
BEGIN
  SELECT string_agg(quote_ident(a.attname), ', ' ORDER BY a.attnum),
         string_agg(coalesce(overrides ->> a.attname, 't.' || quote_ident(a.attname)), ', ' ORDER BY a.attnum)
    INTO cols, exprs
    FROM pg_attribute a
   WHERE a.attrelid = src AND a.attnum > 0 AND NOT a.attisdropped AND a.attgenerated = '';
  EXECUTE format('INSERT INTO %s (%s) SELECT %s FROM %s t JOIN %s m ON m.orig_id = t.id AND m.org_id = t.org_id %s',
                 src, cols, exprs, src, map, coalesce('ORDER BY ' || order_sql, ''));
  GET DIAGNOSTICS n = ROW_COUNT;
  RETURN n;
END $f$;

DO $do$
DECLARE
  v_org uuid := (SELECT id FROM platform.organization WHERE code = current_setting('ww.org_code'));
  v_af int := current_setting('ww.af')::int;
  v_wf int := current_setting('ww.wf')::int;
  v_lf int := current_setting('ww.lf')::int;
  v_n bigint; k int;
BEGIN
  IF v_org IS NULL THEN RAISE EXCEPTION 'organization % not found', current_setting('ww.org_code'); END IF;
  IF EXISTS (SELECT 1 FROM app.asset WHERE org_id = v_org AND short_code ~ '-PF[0-9]{2}$')
     OR EXISTS (SELECT 1 FROM app.work_order WHERE org_id = v_org AND number ~ '-PF[0-9]{2}$')
     OR EXISTS (SELECT 1 FROM app.stock_transaction WHERE org_id = v_org AND idempotency_key ~ ':pf[0-9]{2}$') THEN
    RAISE EXCEPTION 'generated rows already exist for this organization; the set is generated once per database';
  END IF;
  IF v_af > 99 OR v_wf > 99 OR v_lf > 99 THEN RAISE EXCEPTION 'factors are at most 99 (two-digit marker)'; END IF;

  -- 1. assets: (af - 1) copies of every non-catch-all asset; parent links keep pointing at the original parents
  CREATE TEMP TABLE pf_asset_map ON COMMIT DROP AS
    SELECT a.org_id, a.id AS orig_id, uuidv7() AS new_id, g.k
      FROM app.asset a CROSS JOIN generate_series(1, v_af - 1) AS g(k)
     WHERE a.org_id = v_org AND NOT a.is_catch_all;
  v_n := pg_temp.ww_copy('app.asset', 'pf_asset_map', jsonb_build_object(
    'id', 'm.new_id',
    'short_code', 'left(t.short_code, 25) || ''-PF'' || lpad(m.k::text, 2, ''0'')',
    'tag', 'left(t.tag, 94) || ''-PF'' || lpad(m.k::text, 2, ''0'')',
    'serial_number', 'CASE WHEN t.serial_number IS NULL THEN NULL ELSE left(t.serial_number, 144) || ''-PF'' || lpad(m.k::text, 2, ''0'') END',
    'external_key', 'NULL', 'import_batch_id', 'NULL', 'row_version', '1'));
  RAISE NOTICE 'assets inserted: %', v_n;
  -- the asset closure (ctrg_asset_closure_matches_parent, deferred): a self row, and the parent's ancestor rows one deeper
  -- (a copy keeps its original parent, and no copy is a parent, so the parent's closure rows are complete)
  INSERT INTO app.asset_closure (org_id, ancestor_id, descendant_id, depth)
  SELECT m.org_id, m.new_id, m.new_id, 0 FROM pf_asset_map m
  UNION ALL
  SELECT m.org_id, c.ancestor_id, m.new_id, c.depth + 1
    FROM pf_asset_map m
    JOIN app.asset a ON a.org_id = m.org_id AND a.id = m.orig_id AND a.parent_asset_id IS NOT NULL
    JOIN app.asset_closure c ON c.org_id = a.org_id AND c.descendant_id = a.parent_asset_id;

  -- 2a. base work orders when the organization has none (the demo data set carries no work orders): one open order per
  --     original asset (number "WO-PF-nnnnnn-PF00"), the asset's site (the ancestor location node that is a site), a
  --     non-regulated type with its closeout level, a priority, statuses cycled over the open codes plus completed and
  --     cancelled (never closed: a work order is closed through closeout), created over the last 180 days
  IF NOT EXISTS (SELECT 1 FROM app.work_order WHERE org_id = v_org) THEN
    CREATE TEMP TABLE pf_wo_base ON COMMIT DROP AS
      WITH RECURSIVE up AS (
        SELECT l.org_id, l.id AS start_id, l.id, l.parent_id FROM app.location_node l WHERE l.org_id = v_org
        UNION ALL
        SELECT u.org_id, u.start_id, p.id, p.parent_id FROM up u JOIN app.location_node p ON p.org_id = u.org_id AND p.id = u.parent_id
      ), loc_site AS (
        SELECT DISTINCT ON (u.start_id) u.start_id AS location_id, u.id AS site_id
          FROM up u JOIN app.site s ON s.org_id = u.org_id AND s.id = u.id ORDER BY u.start_id
      ), a AS (
        SELECT a.org_id, a.id AS asset_id, a.location_id, ls.site_id, a.name, row_number() OVER (ORDER BY a.short_code) AS n
          FROM app.asset a JOIN loc_site ls ON ls.location_id = a.location_id
         WHERE a.org_id = v_org AND NOT a.is_catch_all AND a.status NOT IN ('retired','disposed')
      ), ty AS (
        SELECT t.type_value_id, t.closeout_level, row_number() OVER (ORDER BY t.type_value_id) AS n, count(*) OVER () AS c
          FROM app.work_order_type_setting t WHERE t.org_id = v_org AND NOT t.regulated AND t.closeout_level <> 'regulated_inspection'
      ), pr AS (
        SELECT p.priority_value_id, row_number() OVER (ORDER BY p.rank) AS n, count(*) OVER () AS c
          FROM app.work_order_priority_setting p WHERE p.org_id = v_org
      )
      SELECT a.org_id, uuidv7() AS id, a.asset_id, a.location_id, a.site_id, a.name, a.n,
             ty.type_value_id, ty.closeout_level, pr.priority_value_id,
             (ARRAY['draft','pending_approval','approved','planned','scheduled','in_progress','completed','cancelled'])[1 + (a.n % 8)::int] AS status,
             (SELECT u.id FROM app.app_user u WHERE u.org_id = v_org AND u.email = 'admin@acme.test') AS actor,
             now() - make_interval(days => (a.n * 11 % 180)::int) AS created_at
        FROM a
        JOIN ty ON ty.n = 1 + (a.n % ty.c)
        JOIN pr ON pr.n = 1 + (a.n % pr.c);
    IF (SELECT count(*) FROM pf_wo_base WHERE actor IS NULL) > 0 THEN RAISE EXCEPTION 'administrator admin@acme.test not found'; END IF;
    INSERT INTO app.work_order (org_id, id, number, title, site_id, location_id, type_id, closeout_level, priority_id, status,
                                qr_code, due_date, first_completed_at, last_completed_at, created_at, created_by, updated_at, updated_by)
    SELECT b.org_id, b.id, 'WO-PF-' || lpad(b.n::text, 6, '0') || '-PF00', left('Check ' || b.name, 200), b.site_id, b.location_id,
           b.type_value_id, b.closeout_level, b.priority_value_id, b.status, substr(md5(b.id::text), 1, 12),
           (b.created_at + interval '14 days')::date,
           CASE WHEN b.status = 'completed' THEN b.created_at + interval '2 days' END,
           CASE WHEN b.status = 'completed' THEN b.created_at + interval '2 days' END,
           b.created_at, b.actor, b.created_at, b.actor
      FROM pf_wo_base b;
    GET DIAGNOSTICS v_n = ROW_COUNT;
    INSERT INTO app.work_order_asset (org_id, id, work_order_id, asset_id, sequence, created_at, created_by, updated_at, updated_by)
    SELECT b.org_id, uuidv7(), b.id, b.asset_id, 1, b.created_at, b.actor, b.created_at, b.actor FROM pf_wo_base b;
    RAISE NOTICE 'base work orders synthesised (the organization had none): %', v_n;
  END IF;

  -- 2b. work orders: (wf - 1) copies of every order that may be inserted (tg_work_order_insert_guard: a Closed order
  --     only arrives through the historical import); asset lines copied for orders that are not closed
  --    (tg_work_order_child_sealed refuses a line under a closed order)
  CREATE TEMP TABLE pf_wo_map ON COMMIT DROP AS
    SELECT w.org_id, w.id AS orig_id, uuidv7() AS new_id, g.k
      FROM app.work_order w CROSS JOIN generate_series(1, v_wf - 1) AS g(k)
     WHERE w.org_id = v_org AND (w.status <> 'closed' OR w.imported);
  v_n := pg_temp.ww_copy('app.work_order', 'pf_wo_map', jsonb_build_object(
    'id', 'm.new_id',
    'number', 'left(t.number, 25) || ''-PF'' || lpad(m.k::text, 2, ''0'')',
    'qr_code', 'substr(md5(m.new_id::text), 1, 12)',
    'provisional_alias', 'CASE WHEN t.provisional_alias IS NULL THEN NULL ELSE left(t.provisional_alias, 55) || ''-PF'' || lpad(m.k::text, 2, ''0'') END',
    'legacy_number', 'CASE WHEN t.legacy_number IS NULL THEN NULL ELSE left(t.legacy_number, 95) || ''-PF'' || lpad(m.k::text, 2, ''0'') END',
    'row_version', '1'));
  RAISE NOTICE 'work orders inserted: %', v_n;
  CREATE TEMP TABLE pf_woa_map ON COMMIT DROP AS
    SELECT l.org_id, l.id AS orig_id, uuidv7() AS new_id, m.k, m.new_id AS new_wo_id
      FROM app.work_order_asset l
      JOIN pf_wo_map m ON m.org_id = l.org_id AND m.orig_id = l.work_order_id
      JOIN app.work_order w ON w.org_id = l.org_id AND w.id = l.work_order_id
     WHERE l.org_id = v_org AND w.status <> 'closed';
  v_n := pg_temp.ww_copy('app.work_order_asset', 'pf_woa_map', jsonb_build_object(
    'id', 'm.new_id', 'work_order_id', 'm.new_wo_id', 'row_version', '1'));
  RAISE NOTICE 'work order asset lines inserted: %', v_n;

  -- 3. stock ledger: (lf - 1) rounds; each round copies the plain rows (no reversal, no return) of the active bins whose
  --    copied rows net to zero or more, positives first, so the balance projection never goes below zero mid-round
  CREATE TEMP TABLE pf_txn_src ON COMMIT DROP AS
    SELECT t.org_id, t.id
      FROM app.stock_transaction t
      JOIN app.stock_location b ON b.org_id = t.org_id AND b.id = t.bin_id AND b.status = 'active'
     WHERE t.org_id = v_org AND t.reverses_transaction_id IS NULL AND t.return_of_transaction_id IS NULL
       AND NOT EXISTS (SELECT 1 FROM app.stock_transaction r WHERE r.org_id = t.org_id
                        AND (r.reverses_transaction_id = t.id OR r.return_of_transaction_id = t.id))
       AND (t.part_id, t.bin_id) IN (
             SELECT x.part_id, x.bin_id FROM app.stock_transaction x
              WHERE x.org_id = v_org AND x.reverses_transaction_id IS NULL AND x.return_of_transaction_id IS NULL
              GROUP BY x.part_id, x.bin_id HAVING sum(x.quantity_base) >= 0);
  CREATE TEMP TABLE pf_txn_map (org_id uuid, orig_id uuid, new_id uuid, k int) ON COMMIT DROP;
  FOR k IN 1 .. v_lf - 1 LOOP
    TRUNCATE pf_txn_map;
    INSERT INTO pf_txn_map SELECT s.org_id, s.id, uuidv7(), k FROM pf_txn_src s;
    v_n := pg_temp.ww_copy('app.stock_transaction', 'pf_txn_map', jsonb_build_object(
      'id', 'm.new_id',
      'idempotency_key', 'left(t.idempotency_key, 214) || '':pf'' || lpad(m.k::text, 2, ''0'')',
      'import_batch_id', 'NULL'), 't.quantity_base DESC, t.recorded_at');
  END LOOP;
  RAISE NOTICE 'stock ledger rounds: %, rows per round: %', v_lf - 1, (SELECT count(*) FROM pf_txn_src);
END $do$;
COMMIT;

-- AC5: generated rows per organization (must be the harness organization only), and the resulting totals
SELECT 'generated' AS what, o.code AS org, 'app.asset' AS tbl, count(*) AS n
  FROM app.asset a JOIN platform.organization o ON o.id = a.org_id WHERE a.short_code ~ '-PF[0-9]{2}$' GROUP BY o.code
UNION ALL
SELECT 'generated', o.code, 'app.work_order', count(*)
  FROM app.work_order w JOIN platform.organization o ON o.id = w.org_id WHERE w.number ~ '-PF[0-9]{2}$' GROUP BY o.code
UNION ALL
SELECT 'generated', o.code, 'app.stock_transaction', count(*)
  FROM app.stock_transaction t JOIN platform.organization o ON o.id = t.org_id WHERE t.idempotency_key ~ ':pf[0-9]{2}$' GROUP BY o.code
UNION ALL
SELECT 'total', o.code, 'app.asset', count(*) FROM app.asset a JOIN platform.organization o ON o.id = a.org_id GROUP BY o.code
UNION ALL
SELECT 'total', o.code, 'app.work_order', count(*) FROM app.work_order w JOIN platform.organization o ON o.id = w.org_id GROUP BY o.code
UNION ALL
SELECT 'total', o.code, 'app.work_order_asset', count(*) FROM app.work_order_asset l JOIN platform.organization o ON o.id = l.org_id GROUP BY o.code
UNION ALL
SELECT 'total', o.code, 'app.stock_transaction', count(*) FROM app.stock_transaction t JOIN platform.organization o ON o.id = t.org_id GROUP BY o.code
ORDER BY 1, 3, 2;
ANALYZE app.asset, app.work_order, app.work_order_asset, app.stock_transaction, app.stock_balance;
