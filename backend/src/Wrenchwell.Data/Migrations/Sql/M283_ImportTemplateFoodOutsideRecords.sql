-- M283 (Run 15 round R8, Food outside and imported records; Functional Spec Pack D R8 sections 3.4, 7 and 9 (proposed M330); FDA-53;
-- Addendum PD29, PD31; fork F1600 (the next free number after M282, build order)). Relaxing only: M001-M130 and M200-M282 are not edited.
-- No new table, no data change: every existing template row keeps its kind.
-- 1. platform.import_template target kind (the M002 unnamed CHECK import_template_target_kind_check, last restated by M255) gains
--    food_outside_records (the CSV import of outside and imported Food history: rows become non-regulated pack records of fda_outside_record
--    or fda_imported_record through IKeyedPackRecords.GetOrCreateAsync with source_ref batch:<batch id>:<row number>; never a regulated type).
--    The CURRENT list on disk (M255: M079 list plus refrigerant_history) is restated in full and the constraint name is kept (Run 3
--    ListsImportIsolationTests, Run 7 R3UsersImportTests and Run 5 R4 K233 read it by name). The template row (food_outside_records v1)
--    comes from system-seed.json import_templates with the C# columns (the Developer's, M255 precedent), not from this migration.
-- Not changed (verified on disk, the spec's "batch and plan kind CHECKs" do not exist): app.import_batch has no kind column (it names its
-- template through import_template_id); app.import_row_result.target_record_type is a 1 to 60 text (fda_outside_record and
-- fda_imported_record fit); there is no import plan table. app.pack_record.source_ref (M236, 1 to 200 non-space characters) and
-- ux_pack_record_source_ref already serve the batch:<id>:<row> key and the re-import idempotency.
-- Unchanged: grants (SELECT to ww_app and ww_operator), the row version trigger. platform.import_template is platform reference data
-- (no org_id, no RLS by design, M002). No SECURITY DEFINER function.
-- Re-runnable: the CHECK is dropped IF EXISTS before it is added.
-- Locks: the CHECK swap is a DROP then ADD NOT VALID (a short ACCESS EXCLUSIVE lock on platform.import_template, a handful of platform
-- rows, no scan) then VALIDATE (a scan without rewrite under SHARE UPDATE EXCLUSIVE).

ALTER TABLE platform.import_template DROP CONSTRAINT IF EXISTS import_template_target_kind_check;
ALTER TABLE platform.import_template ADD CONSTRAINT import_template_target_kind_check CHECK (target_kind IN (
  'asset_classes','locations','assets','meters','meter_readings',
  'asset_hierarchy','work_orders',
  'parts','stock_levels','vendors',
  'kpi_targets','report_budgets',
  'users',
  'refrigerant_history',
  'food_outside_records')) NOT VALID;
ALTER TABLE platform.import_template VALIDATE CONSTRAINT import_template_target_kind_check;
