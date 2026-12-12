-- M218 (Run 13 round R3, Pack B Fleet maintenance, retention and periodic inspection; Functional Spec Fleet R3 section 2; Addendum FL7,
-- FL15, FL16, FL26; build contract r3_contract.md items 1, 6, 7, 9, 11; rulings F1200, F1205, F1214, F1225). Additive and relaxing only:
-- M001-M130 and M200-M217 are not edited. No new table, no data change (existing rows keep null, the default, or a value the widened CHECK
-- still holds). Frozen triggers are not replaced: where a new column needs protection a new trigger carries it (the M211 pattern).
-- 1. app.pm_target (FLT-20; contract 1; F1214): a PM targets the assets carrying a pack flag.
--    a. pack_flag_code text NULL (1 to 60, the length of platform.pack_flag_definition.code): the flag code (fleet_bus). A code, not a FK to
--       platform.pack_flag_definition, as the spec and the tests name it; the service resolves it against the switched-on pack's flags.
--    b. pm_target_target_type_check (M051) restated with 'pack_flag' (asset, asset_class, location, stop kept).
--    c. ck_pm_target_reference (M051) restated with the branch pack_flag (pack_flag_code set, every other reference null); the four earlier
--       branches are unchanged. ck_pm_target_pack_flag_code: pack_flag_code is set exactly on a pack_flag target (every existing row has
--       null and is not pack_flag).
--    d. ux_pm_target_pack_flag_live: one live flag target per schedule, flag and site (ux_pm_target_live of M047 keys on
--       coalesce(asset_id, asset_class_id, location_id), which is null for a flag target, so it cannot hold one).
--    e. tg_immutable_pack_flag_code (WW003): the flag of a target never changes (the M051 tg_immutable_keys is frozen and keeps its list).
-- 2. app.pm_schedule.completion_sources jsonb NULL (FLT-20, FLT-35, FLT-41; FL15; contract 6): the record types whose signed record completes
--    a cycle (for example [{"record_type": "periodic_inspection_report", ...}]); a JSON array when set (ck_pm_schedule_completion_sources).
--    Null keeps every existing PM completed as before; the core tracker seal of a PM that has sources is refused by the service (409
--    pm_completion_by_record). Written by the pack's pm_definitions handler; not frozen (a newer content version re-applies it).
-- 3. app.custom_field_type_requirement (FLT-19; FL7; contract 7):
--    a. default_value text NULL (1 to 2000, the bound of app.custom_field_value.value_text): the value a work order of the type is stamped
--       with at create (nature repair).
--    b. asset_class_code text NULL (1 to 120, the length of app.asset_class.pack_item_code): the requirement applies only to work orders on
--       an asset of that pack class code (vehicle); null applies to every order of the type (every existing row).
--    Both are updatable (a newer content version re-applies the mapping); the M034 tg_immutable_keys is unchanged.
-- 4. app.custom_field_definition.pack_item_code text NULL (FLT-19; manifest key custom_fields; the M127 pattern for asset classes and
--    checklist templates): the code of the pack item a field was provisioned from (nature), so a rename keeps the link and a second
--    switch-on finds the field instead of provisioning it again. Write-once (tg_b_custom_field_definition_pack_item_write_once, the M095
--    app.tg_r3_write_once, WW001). One field per organization, target and item code (ux_custom_field_definition_pack_item, partial).
-- 5. app.derived_validity.derived_validity_derivation_code_check (M100) restated with 'earliest_component_plus_months' (FLT-39; FL16): the
--    validity of a component set (earliest passing component date plus the months of the rule); the three earlier codes are kept.
-- 6. app.work_order_clock.content_version_id uuid NULL (F1205, FL26; contract 11): the pack content version of the template a clock was
--    started from (FK platform.pack_content_version (id), the single-column key of that platform table, as M211 hold.content_version_id);
--    null for a clock with no pack source (every existing row). A start stamp: never changed after the insert (tg_immutable_content_stamp,
--    WW003; the M085 tg_immutable_keys is frozen and keeps its list).
-- No change is needed for app.pack_record_link role follow_up_of (M113 role is a code pattern ^[a-z][a-z0-9_]{0,39}$ with no list).
-- Locks: ADD COLUMN nullable, no default (catalog only, no rewrite); each new CHECK and FK is added NOT VALID and validated after (a scan
-- without rewrite under SHARE UPDATE EXCLUSIVE); each restated CHECK is a DROP then ADD NOT VALID then VALIDATE (a short ACCESS EXCLUSIVE lock
-- on app.pm_target and app.derived_validity, small tables); the new indexes are partial (rows with a value only, none today); CREATE TRIGGER
-- takes a short SHARE ROW EXCLUSIVE lock on app.pm_target, app.custom_field_definition and app.work_order_clock.

-- ---------------------------------------------------------------- 1. pm_target by pack flag
ALTER TABLE app.pm_target ADD COLUMN pack_flag_code text;
ALTER TABLE app.pm_target ADD CONSTRAINT ck_pm_target_pack_flag_code_length CHECK (
  pack_flag_code IS NULL OR char_length(pack_flag_code) BETWEEN 1 AND 60) NOT VALID;
ALTER TABLE app.pm_target VALIDATE CONSTRAINT ck_pm_target_pack_flag_code_length;
ALTER TABLE app.pm_target DROP CONSTRAINT pm_target_target_type_check;
ALTER TABLE app.pm_target ADD CONSTRAINT pm_target_target_type_check CHECK (target_type IN ('asset','asset_class','location','stop','pack_flag')) NOT VALID;
ALTER TABLE app.pm_target VALIDATE CONSTRAINT pm_target_target_type_check;
-- exactly the reference of the target type; a flag target names its flag code and nothing else
ALTER TABLE app.pm_target DROP CONSTRAINT ck_pm_target_reference;
ALTER TABLE app.pm_target ADD CONSTRAINT ck_pm_target_reference CHECK (
  (target_type = 'asset' AND asset_id IS NOT NULL AND asset_class_id IS NULL AND location_id IS NULL AND stop_location_id IS NULL)
  OR (target_type = 'asset_class' AND asset_class_id IS NOT NULL AND asset_id IS NULL AND location_id IS NULL AND stop_location_id IS NULL)
  OR (target_type = 'location' AND location_id IS NOT NULL AND asset_id IS NULL AND asset_class_id IS NULL AND stop_location_id IS NULL)
  OR (target_type = 'stop' AND asset_class_id IS NULL AND location_id IS NULL AND num_nonnulls(asset_id, stop_location_id) = 1)
  OR (target_type = 'pack_flag' AND pack_flag_code IS NOT NULL AND asset_id IS NULL AND asset_class_id IS NULL AND location_id IS NULL AND stop_location_id IS NULL)) NOT VALID;
ALTER TABLE app.pm_target VALIDATE CONSTRAINT ck_pm_target_reference;
ALTER TABLE app.pm_target ADD CONSTRAINT ck_pm_target_pack_flag_code CHECK ((target_type = 'pack_flag') = (pack_flag_code IS NOT NULL)) NOT VALID;
ALTER TABLE app.pm_target VALIDATE CONSTRAINT ck_pm_target_pack_flag_code;
-- one live flag target per schedule, flag and site
CREATE UNIQUE INDEX ux_pm_target_pack_flag_live ON app.pm_target (org_id, pm_schedule_id, pack_flag_code, site_id)
  WHERE target_type = 'pack_flag' AND removed_at IS NULL;
CREATE INDEX ix_pm_target_pack_flag_code ON app.pm_target (org_id, pack_flag_code) WHERE pack_flag_code IS NOT NULL;
CREATE TRIGGER tg_immutable_pack_flag_code BEFORE UPDATE ON app.pm_target FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable('pack_flag_code');

-- ---------------------------------------------------------------- 2. pm_schedule completion sources
ALTER TABLE app.pm_schedule ADD COLUMN completion_sources jsonb;
ALTER TABLE app.pm_schedule ADD CONSTRAINT ck_pm_schedule_completion_sources CHECK (
  completion_sources IS NULL OR jsonb_typeof(completion_sources) = 'array') NOT VALID;
ALTER TABLE app.pm_schedule VALIDATE CONSTRAINT ck_pm_schedule_completion_sources;

-- ---------------------------------------------------------------- 3. custom_field_type_requirement default and class scope
ALTER TABLE app.custom_field_type_requirement ADD COLUMN default_value text;
ALTER TABLE app.custom_field_type_requirement ADD CONSTRAINT ck_custom_field_type_requirement_default_value CHECK (
  default_value IS NULL OR char_length(default_value) BETWEEN 1 AND 2000) NOT VALID;
ALTER TABLE app.custom_field_type_requirement VALIDATE CONSTRAINT ck_custom_field_type_requirement_default_value;
ALTER TABLE app.custom_field_type_requirement ADD COLUMN asset_class_code text;
ALTER TABLE app.custom_field_type_requirement ADD CONSTRAINT ck_custom_field_type_requirement_asset_class_code CHECK (
  asset_class_code IS NULL OR char_length(asset_class_code) BETWEEN 1 AND 120) NOT VALID;
ALTER TABLE app.custom_field_type_requirement VALIDATE CONSTRAINT ck_custom_field_type_requirement_asset_class_code;

-- ---------------------------------------------------------------- 4. custom_field_definition pack item code
ALTER TABLE app.custom_field_definition ADD COLUMN pack_item_code text;
ALTER TABLE app.custom_field_definition ADD CONSTRAINT ck_custom_field_definition_pack_item_code CHECK (
  pack_item_code IS NULL OR char_length(pack_item_code) BETWEEN 1 AND 120) NOT VALID;
ALTER TABLE app.custom_field_definition VALIDATE CONSTRAINT ck_custom_field_definition_pack_item_code;
CREATE UNIQUE INDEX ux_custom_field_definition_pack_item ON app.custom_field_definition (org_id, applies_to, pack_item_code) WHERE pack_item_code IS NOT NULL;
CREATE TRIGGER tg_b_custom_field_definition_pack_item_write_once BEFORE UPDATE ON app.custom_field_definition FOR EACH ROW EXECUTE FUNCTION app.tg_r3_write_once('pack_item_code');

-- ---------------------------------------------------------------- 5. derived_validity derivation of a component set
ALTER TABLE app.derived_validity DROP CONSTRAINT derived_validity_derivation_code_check;
ALTER TABLE app.derived_validity ADD CONSTRAINT derived_validity_derivation_code_check CHECK (
  derivation_code IN ('inspection_hard_max','end_of_month_plus_months','performed_plus_days','earliest_component_plus_months')) NOT VALID;
ALTER TABLE app.derived_validity VALIDATE CONSTRAINT derived_validity_derivation_code_check;

-- ---------------------------------------------------------------- 6. work_order_clock content stamp
ALTER TABLE app.work_order_clock ADD COLUMN content_version_id uuid;
ALTER TABLE app.work_order_clock ADD CONSTRAINT fk_work_order_clock_content_version_id FOREIGN KEY (content_version_id) REFERENCES platform.pack_content_version (id) NOT VALID;
ALTER TABLE app.work_order_clock VALIDATE CONSTRAINT fk_work_order_clock_content_version_id;
CREATE INDEX ix_work_order_clock_content_version_id ON app.work_order_clock (content_version_id) WHERE content_version_id IS NOT NULL;
CREATE TRIGGER tg_immutable_content_stamp BEFORE UPDATE ON app.work_order_clock FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable('content_version_id');
