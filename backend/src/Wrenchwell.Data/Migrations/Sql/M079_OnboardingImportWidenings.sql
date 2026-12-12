-- M079 (Run 7 round R3, onboarding finish: ONB-R7-1 users import, ONB-R7-5 interactive column mapping; Functional Spec
-- Onboarding v1 sections 3.1 and 3.2; rulings DB-1 (renumbered at Gate 3: the spec's M075 is this M079, M075-M078 having been
-- taken by round R2), RB-1 to RB-8, RB-13). Additive only: M001-M078 are not edited. Nothing is deleted and no existing value
-- is rewritten. No table is created.
-- 1. platform.import_template_target_kind_check (latest M071) gains users (ONB-R7-1: a CSV row becomes a PENDING INVITATION
--    through the existing invite code, never a user with a password): dropped and re-added under its own name with every
--    earlier value kept (the M020 / M043 / M066 / M071 pattern), NOT VALID and then validated. The template row (users v1,
--    spec 5.1 columns) comes from system-seed.json import_templates.
-- 2. app.import_batch.column_map jsonb NULL (ONB-R7-5, spec 3.1): the person's mapping {"<source header as written, trimmed>":
--    "<template column name>"} saved at upload; the stored source file stays byte-identical and the map is re-applied by
--    every run (dry run, commit, redaction, error file). Null = no mapping (every batch before this migration, and every
--    upload whose headers already fit). Header names only, never cell values. Shape (ck_import_batch_column_map, through the
--    IMMUTABLE helper app.import_column_map_valid): a JSON object of 1 to 100 pairs whose keys and values are strings of 1 to
--    100 characters. The service checks the rest first (422 column_map_invalid: two sources to one target, a target that is
--    not a template column, a required column uncovered); this CHECK is the floor.
--    Immutable once written (tg_import_batch_column_map_immutable, platform.tg_immutable, WW003): the map is set in the
--    upload INSERT and never changed afterwards by any role through any route (ONB-R7-5-AC5: a tamper after upload is
--    impossible; the structural test names the single writer, ImportService upload). A NULL map stays NULL.
-- Locks: the CHECK swap takes a brief ACCESS EXCLUSIVE lock on platform.import_template (a handful of platform rows) and its
-- VALIDATE scans that table once. ADD COLUMN of a nullable jsonb without a default is catalog-only (no rewrite); the new CHECK
-- is added NOT VALID and validated (a SHARE UPDATE EXCLUSIVE scan of app.import_batch; every existing row is NULL).

-- ---------------------------------------------------------------- 1. import template kinds (ONB-R7-1)
ALTER TABLE platform.import_template DROP CONSTRAINT import_template_target_kind_check;
ALTER TABLE platform.import_template ADD CONSTRAINT import_template_target_kind_check CHECK (target_kind IN (
  'asset_classes','locations','assets','meters','meter_readings',
  'asset_hierarchy','work_orders',
  'parts','stock_levels','vendors',
  'kpi_targets','report_budgets',
  'users')) NOT VALID;
ALTER TABLE platform.import_template VALIDATE CONSTRAINT import_template_target_kind_check;

-- ---------------------------------------------------------------- 2. import_batch.column_map (ONB-R7-5)
-- shape of a column map: an object of 1 to 100 pairs, keys and values strings of 1 to 100 characters (CASE first: the
-- object functions raise on a non-object, and AND does not fix an evaluation order)
CREATE FUNCTION app.import_column_map_valid(m jsonb) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$
  SELECT CASE WHEN jsonb_typeof(m) IS DISTINCT FROM 'object' THEN false
              ELSE (SELECT count(*) FROM jsonb_object_keys(m)) BETWEEN 1 AND 100
                   AND NOT EXISTS (SELECT 1 FROM jsonb_each(m) e
                                   WHERE char_length(e.key) NOT BETWEEN 1 AND 100
                                      OR jsonb_typeof(e.value) <> 'string'
                                      OR char_length(e.value #>> '{}') NOT BETWEEN 1 AND 100)
         END
$$;
-- M001 revokes EXECUTE on new functions from PUBLIC (default privileges): the application role evaluates the CHECK when it
-- writes a batch, so it needs EXECUTE; nothing else is granted
GRANT EXECUTE ON FUNCTION app.import_column_map_valid(jsonb) TO ww_app;

ALTER TABLE app.import_batch ADD COLUMN column_map jsonb;
ALTER TABLE app.import_batch ADD CONSTRAINT ck_import_batch_column_map
  CHECK (column_map IS NULL OR app.import_column_map_valid(column_map)) NOT VALID;
ALTER TABLE app.import_batch VALIDATE CONSTRAINT ck_import_batch_column_map;

-- written once, in the upload INSERT; never changed afterwards (WW003)
CREATE TRIGGER tg_import_batch_column_map_immutable BEFORE UPDATE OF column_map ON app.import_batch
  FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable('column_map');
