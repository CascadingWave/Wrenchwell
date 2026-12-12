-- M066 (Run 5 round R4, value lists widened for counts, calibration, imports and reminders: INV-01, INV-28, INV-30, INV-33;
-- R4 build contract sections 0 (K229, K233, K236) and 1). Additive only; M001-M065 are not edited. Each CHECK is dropped and
-- re-added under its own name with every earlier value kept (the M020 / M043 / M055 / M062 pattern), NOT VALID and then
-- validated. Nothing is deleted and no existing value is rewritten.
-- 1. platform.import_template_target_kind_check (latest M043) gains parts, stock_levels and vendors (K233). The template
--    rows themselves come from system-seed.json import_templates (owned with the C# columns by the builders).
-- 2. app.reminder_log.item_type (reminder_log_item_type_check, latest M062) gains stock_lot (shelf-life reminders, INV-01)
--    and calibration_record (calibration due reminders, INV-30), the PMS-22 reminder service's new sources (K236).
-- 3. app.work_order.source (work_order_source_check, latest M055) gains calibration: the one corrective order of an
--    out-of-tolerance calibration approval (K229). ck_work_order_rule_provenance (M055) is unchanged ('rule' only).
-- Not here, by design: app.file_object.attached_to_type has no value CHECK (M003: a length 1 to 60 only), so
-- 'calibration_record' needs no widening.
-- Locks: DROP / ADD CONSTRAINT takes a brief ACCESS EXCLUSIVE lock on each table; each VALIDATE scans its table once under
-- SHARE UPDATE EXCLUSIVE (writes continue). Flagged: app.work_order holds every order of Runs 3 to 5 (small in every known
-- environment).

-- ---------------------------------------------------------------- 1. import template kinds (K233)
ALTER TABLE platform.import_template DROP CONSTRAINT import_template_target_kind_check;
ALTER TABLE platform.import_template ADD CONSTRAINT import_template_target_kind_check CHECK (target_kind IN (
  'asset_classes','locations','assets','meters','meter_readings',
  'asset_hierarchy','work_orders',
  'parts','stock_levels','vendors')) NOT VALID;
ALTER TABLE platform.import_template VALIDATE CONSTRAINT import_template_target_kind_check;

-- ---------------------------------------------------------------- 2. reminder item types (K236)
ALTER TABLE app.reminder_log DROP CONSTRAINT reminder_log_item_type_check;
ALTER TABLE app.reminder_log ADD CONSTRAINT reminder_log_item_type_check CHECK (
  item_type IN ('pm_instance','pm_cycle','clock','inspection','vendor_insurance_certificate','stock_lot','calibration_record')) NOT VALID;
ALTER TABLE app.reminder_log VALIDATE CONSTRAINT reminder_log_item_type_check;

-- ---------------------------------------------------------------- 3. work order source calibration (K229)
ALTER TABLE app.work_order DROP CONSTRAINT work_order_source_check;
ALTER TABLE app.work_order ADD CONSTRAINT work_order_source_check CHECK (
  source IN ('request','manual','template','failed_step','pm','follow_up','import','rule','calibration')) NOT VALID;
ALTER TABLE app.work_order VALIDATE CONSTRAINT work_order_source_check;
