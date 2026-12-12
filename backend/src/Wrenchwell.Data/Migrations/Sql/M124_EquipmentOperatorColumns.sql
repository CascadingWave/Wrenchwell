-- M124 (Run 12 round R4, Pack A Safety equipment and operators; Functional Spec Safety R4 section 2; Addendum S14, S19, S38; SAF-36, SAF-05,
-- SAF-57, SAF-59, SAF-60, SAF-61). Additive and relaxing only: M001-M123 and M200-M210 are not edited. No new table.
-- Verified on disk and NOT changed here: app.qualification_requirement.check_at already holds checkout (M116, cardinality 1 to 4, F512);
-- app.inspection_record.description already exists (M037, nullable, 1 to 2000 characters).
-- 1. on_fail of app.checklist_template_step and of its snapshot app.work_order_step (M037, unnamed CHECKs, so the generated names
--    <table>_on_fail_check) and on_out_of_range of both (M100, ck_<table>_on_out_of_range) gain out_of_service (S19: a failed item or an
--    out-of-limit reading sets the asset out of service). Each list is restated in full under the same name. The work_order_step snapshot
--    stays immutable (tg_immutable_keys of M100 is unchanged: it names on_fail and on_out_of_range already).
-- 2. app.qualification_type.max_validity_months integer NULL (> 0) and max_validity_citation text NULL (1 to 500 characters trimmed; required
--    when the months are set): the evaluation interval is pack data with its source, never a literal in code (S38).
-- 3. app.qualification.evaluated_on date NULL. "Required when the type has a maximum" crosses two tables, so it is the qualification service's
--    rule (422 qualification_validity_exceeds_maximum and the required check), not a CHECK or a trigger here.
-- 4. app.checklist_template.inspection_tier text NULL in (initial, frequent, periodic) (SAF-59, SAF-60).
-- 5. app.asset_status_event.idle_since date NULL, only on a move to standby or mothballed (SAF-60). "Not in the future" is the service's rule
--    (DB clock in the site zone). The table stays append-only (tg_reject_update).
-- 6. app.pm_schedule.basis_kind text NULL in (manufacturer_recommendation, recognized_good_practice, operating_experience) and basis_note
--    text NULL, 3 to 1000 characters trimmed (SAF-05). The PM definition columns live on app.pm_schedule (authority, requirement_text,
--    source_citation); app.pm_schedule_version holds a jsonb snapshot of them, so it gains no column. When the basis is required (flagged
--    asset, inspection or test kind) and when operating_experience needs its note are the service's rules (PmScheduleSupport).
-- Locks: ADD COLUMN nullable without default (catalog only, no rewrite); every CHECK is added NOT VALID and validated after (a scan without
-- rewrite under SHARE UPDATE EXCLUSIVE); each CHECK swap (DROP then ADD NOT VALID) takes a short ACCESS EXCLUSIVE lock on its table.

-- ---------------------------------------------------------------- 1. on_fail and on_out_of_range + out_of_service
ALTER TABLE app.checklist_template_step DROP CONSTRAINT checklist_template_step_on_fail_check;
ALTER TABLE app.checklist_template_step ADD CONSTRAINT checklist_template_step_on_fail_check CHECK (
  on_fail IN ('none','follow_up','notify','follow_up_and_notify','out_of_service')) NOT VALID;
ALTER TABLE app.checklist_template_step VALIDATE CONSTRAINT checklist_template_step_on_fail_check;
ALTER TABLE app.work_order_step DROP CONSTRAINT work_order_step_on_fail_check;
ALTER TABLE app.work_order_step ADD CONSTRAINT work_order_step_on_fail_check CHECK (
  on_fail IN ('none','follow_up','notify','follow_up_and_notify','out_of_service')) NOT VALID;
ALTER TABLE app.work_order_step VALIDATE CONSTRAINT work_order_step_on_fail_check;
ALTER TABLE app.checklist_template_step DROP CONSTRAINT ck_checklist_template_step_on_out_of_range;
ALTER TABLE app.checklist_template_step ADD CONSTRAINT ck_checklist_template_step_on_out_of_range CHECK (
  on_out_of_range IN ('none','notify','follow_up','follow_up_and_notify','out_of_service')) NOT VALID;
ALTER TABLE app.checklist_template_step VALIDATE CONSTRAINT ck_checklist_template_step_on_out_of_range;
ALTER TABLE app.work_order_step DROP CONSTRAINT ck_work_order_step_on_out_of_range;
ALTER TABLE app.work_order_step ADD CONSTRAINT ck_work_order_step_on_out_of_range CHECK (
  on_out_of_range IN ('none','notify','follow_up','follow_up_and_notify','out_of_service')) NOT VALID;
ALTER TABLE app.work_order_step VALIDATE CONSTRAINT ck_work_order_step_on_out_of_range;

-- ---------------------------------------------------------------- 2. qualification_type maximum validity
ALTER TABLE app.qualification_type ADD COLUMN max_validity_months integer;
ALTER TABLE app.qualification_type ADD COLUMN max_validity_citation text;
ALTER TABLE app.qualification_type ADD CONSTRAINT ck_qualification_type_max_validity_months CHECK (
  max_validity_months IS NULL OR max_validity_months > 0) NOT VALID;
ALTER TABLE app.qualification_type VALIDATE CONSTRAINT ck_qualification_type_max_validity_months;
ALTER TABLE app.qualification_type ADD CONSTRAINT ck_qualification_type_max_validity_citation CHECK (
  (max_validity_citation IS NULL OR char_length(btrim(max_validity_citation)) BETWEEN 1 AND 500)
  AND (max_validity_months IS NULL OR max_validity_citation IS NOT NULL)) NOT VALID;
ALTER TABLE app.qualification_type VALIDATE CONSTRAINT ck_qualification_type_max_validity_citation;

-- ---------------------------------------------------------------- 3. qualification.evaluated_on
ALTER TABLE app.qualification ADD COLUMN evaluated_on date;

-- ---------------------------------------------------------------- 4. checklist_template.inspection_tier
ALTER TABLE app.checklist_template ADD COLUMN inspection_tier text;
ALTER TABLE app.checklist_template ADD CONSTRAINT ck_checklist_template_inspection_tier CHECK (
  inspection_tier IS NULL OR inspection_tier IN ('initial','frequent','periodic')) NOT VALID;
ALTER TABLE app.checklist_template VALIDATE CONSTRAINT ck_checklist_template_inspection_tier;

-- ---------------------------------------------------------------- 5. asset_status_event.idle_since
ALTER TABLE app.asset_status_event ADD COLUMN idle_since date;
ALTER TABLE app.asset_status_event ADD CONSTRAINT ck_asset_status_event_idle_since CHECK (
  idle_since IS NULL OR to_status IN ('standby','mothballed')) NOT VALID;
ALTER TABLE app.asset_status_event VALIDATE CONSTRAINT ck_asset_status_event_idle_since;

-- ---------------------------------------------------------------- 6. pm_schedule basis
ALTER TABLE app.pm_schedule ADD COLUMN basis_kind text;
ALTER TABLE app.pm_schedule ADD COLUMN basis_note text;
ALTER TABLE app.pm_schedule ADD CONSTRAINT ck_pm_schedule_basis_kind CHECK (
  basis_kind IS NULL OR basis_kind IN ('manufacturer_recommendation','recognized_good_practice','operating_experience')) NOT VALID;
ALTER TABLE app.pm_schedule VALIDATE CONSTRAINT ck_pm_schedule_basis_kind;
ALTER TABLE app.pm_schedule ADD CONSTRAINT ck_pm_schedule_basis_note CHECK (
  basis_note IS NULL OR char_length(btrim(basis_note)) BETWEEN 3 AND 1000) NOT VALID;
ALTER TABLE app.pm_schedule VALIDATE CONSTRAINT ck_pm_schedule_basis_note;
