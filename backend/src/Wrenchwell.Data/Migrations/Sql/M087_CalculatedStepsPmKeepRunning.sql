-- M087 (Run 9 round R1, PEN-07 calculated checklist step, PEN-12 keep-running PM, PEN-02 hour reminders; Functional Spec Pack
-- enablement R1 section 2.2; Addendum D19, D28, D29; build fork K501). Additive or widening only: M001-M086 are not edited; no
-- existing value is rewritten.
-- 1. Calculated steps: the step_type CHECKs of app.checklist_template_step, app.work_order_step and app.inspection_reading gain
--    'calculated' (drop and re-add under the same names, NOT VALID then VALIDATE); ck_checklist_template_step_number_fields lets a
--    calculated step name the unit of its result (no range, no meter) and ck_work_order_step_number_value lets a calculated step hold
--    its numeric result and out_of_tolerance flag (K501); template step columns name the calculation, its version, the parameter set
--    code, the input map (input name to "step:<sequence>" of the same version, or a constant string), the result and the pass result;
--    the instance step names the run. A template step stays frozen with its version (tg_checklist_version_child_frozen): the new
--    columns apply to new draft versions.
-- 2. app.pm_schedule.keep_running_when_out_of_service (PEN-12): refused on a regulated PM (a regulated PM already keeps running).
-- 3. app.reminder_log item types: clock_hours_warning and clock_escalation (PEN-02). M085 already admitted both; the CHECK is re-stated
--    here unchanged (same list, same name) so the R1 migration that the K-brief build order names carries it (no widening, no value
--    rewritten).
-- Locks: ACCESS EXCLUSIVE briefly on the three step tables, app.pm_schedule and app.reminder_log (CHECK re-adds validated after).

-- ---------------------------------------------------------------- 1. calculated steps (PEN-07)
ALTER TABLE app.checklist_template_step DROP CONSTRAINT checklist_template_step_step_type_check;
ALTER TABLE app.checklist_template_step ADD CONSTRAINT checklist_template_step_step_type_check CHECK (step_type IN ('check','number','text','photo','signature','pick_list','calculated')) NOT VALID;
ALTER TABLE app.checklist_template_step VALIDATE CONSTRAINT checklist_template_step_step_type_check;
ALTER TABLE app.work_order_step DROP CONSTRAINT work_order_step_step_type_check;
ALTER TABLE app.work_order_step ADD CONSTRAINT work_order_step_step_type_check CHECK (step_type IN ('check','number','text','photo','signature','pick_list','calculated')) NOT VALID;
ALTER TABLE app.work_order_step VALIDATE CONSTRAINT work_order_step_step_type_check;
ALTER TABLE app.inspection_reading DROP CONSTRAINT inspection_reading_step_type_check;
ALTER TABLE app.inspection_reading ADD CONSTRAINT inspection_reading_step_type_check CHECK (step_type IN ('check','number','text','photo','signature','pick_list','calculated')) NOT VALID;
ALTER TABLE app.inspection_reading VALIDATE CONSTRAINT inspection_reading_step_type_check;
-- a calculated step may name the unit of its result; range and meter stay number-only
ALTER TABLE app.checklist_template_step DROP CONSTRAINT ck_checklist_template_step_number_fields;
ALTER TABLE app.checklist_template_step ADD CONSTRAINT ck_checklist_template_step_number_fields CHECK (
  step_type = 'number' OR (min_value IS NULL AND max_value IS NULL AND meter_id IS NULL AND (unit_id IS NULL OR step_type = 'calculated'))) NOT VALID;
ALTER TABLE app.checklist_template_step VALIDATE CONSTRAINT ck_checklist_template_step_number_fields;
-- a calculated step holds its numeric result and its out-of-tolerance flag like a number step (no unit: the result is the calculation's)
ALTER TABLE app.work_order_step DROP CONSTRAINT ck_work_order_step_number_value;
ALTER TABLE app.work_order_step ADD CONSTRAINT ck_work_order_step_number_value CHECK (
  (value_number IS NULL AND NOT out_of_tolerance OR step_type IN ('number','calculated'))
  AND (result <> 'done' OR step_type <> 'number' OR (value_number IS NOT NULL AND unit IS NOT NULL))) NOT VALID;
ALTER TABLE app.work_order_step VALIDATE CONSTRAINT ck_work_order_step_number_value;
ALTER TABLE app.checklist_template_step ADD COLUMN calculation_name text CHECK (calculation_name IS NULL OR calculation_name ~ '^[a-z][a-z0-9_]{1,59}$');
ALTER TABLE app.checklist_template_step ADD COLUMN calculation_version integer CHECK (calculation_version IS NULL OR calculation_version >= 1);
ALTER TABLE app.checklist_template_step ADD COLUMN parameter_set_code text CHECK (parameter_set_code IS NULL OR (parameter_set_code ~ '^[a-z][a-z0-9_]*(\.[a-z0-9_]+)*$' AND length(parameter_set_code) <= 120));
ALTER TABLE app.checklist_template_step ADD COLUMN input_map jsonb CHECK (input_map IS NULL OR (jsonb_typeof(input_map) = 'object' AND NOT jsonb_path_exists(input_map, '$.* ? (@.type() != "string")')));
ALTER TABLE app.checklist_template_step ADD COLUMN result_name text CHECK (result_name IS NULL OR result_name ~ '^[a-z][a-z0-9_]{0,59}$');
ALTER TABLE app.checklist_template_step ADD COLUMN pass_result_name text CHECK (pass_result_name IS NULL OR pass_result_name ~ '^[a-z][a-z0-9_]{0,59}$');
-- a calculated step names its calculation, version, parameter set, inputs and result; no other step type names any of them
ALTER TABLE app.checklist_template_step ADD CONSTRAINT ck_checklist_template_step_calculated CHECK (
  (step_type = 'calculated') = (calculation_name IS NOT NULL)
  AND (step_type <> 'calculated' OR (calculation_version IS NOT NULL AND parameter_set_code IS NOT NULL AND input_map IS NOT NULL AND result_name IS NOT NULL))
  AND (step_type = 'calculated' OR (calculation_version IS NULL AND parameter_set_code IS NULL AND input_map IS NULL AND result_name IS NULL AND pass_result_name IS NULL)));
ALTER TABLE app.work_order_step ADD COLUMN calculation_run_id uuid;
ALTER TABLE app.work_order_step ADD CONSTRAINT ck_work_order_step_calculation_run CHECK (calculation_run_id IS NULL OR step_type = 'calculated');
ALTER TABLE app.work_order_step ADD CONSTRAINT fk_work_order_step_calculation_run_id FOREIGN KEY (org_id, calculation_run_id) REFERENCES app.calc_run (org_id, id) NOT VALID;
ALTER TABLE app.work_order_step VALIDATE CONSTRAINT fk_work_order_step_calculation_run_id;
CREATE INDEX ix_work_order_step_calculation_run_id ON app.work_order_step (org_id, calculation_run_id) WHERE calculation_run_id IS NOT NULL;

-- ---------------------------------------------------------------- 2. keep-running PM (PEN-12)
ALTER TABLE app.pm_schedule ADD COLUMN keep_running_when_out_of_service boolean NOT NULL DEFAULT false;
ALTER TABLE app.pm_schedule ADD CONSTRAINT ck_pm_schedule_keep_running CHECK (NOT keep_running_when_out_of_service OR NOT regulated);

-- ---------------------------------------------------------------- 3. reminder item types (PEN-02; re-stated unchanged, see header)
ALTER TABLE app.reminder_log DROP CONSTRAINT reminder_log_item_type_check;
ALTER TABLE app.reminder_log ADD CONSTRAINT reminder_log_item_type_check CHECK (
  item_type IN ('pm_instance','pm_cycle','clock','inspection','vendor_insurance_certificate','stock_lot','calibration_record','clock_hours_warning','clock_escalation')) NOT VALID;
ALTER TABLE app.reminder_log VALIDATE CONSTRAINT reminder_log_item_type_check;
