-- M280 (Run 15 round R7, the review of a calibration record; Functional Spec Pack D R7 sections 2 P7 and P19, 3.1, 3.5 and 10 (proposed
-- M321); FDA-36; Addendum PD27, PD31; fork F1600 (the next free number)). Relaxing only: M001-M130 and M200-M279 are not edited. No new
-- table, no data change: every existing template and task keeps its subject kinds.
-- 1. app.review_task_template.subject_kinds (ck_review_task_template_subject_kinds, M086, array containment) gains calibration_record:
--    the pack review template food.review_calibration names subject kind calibration_record (event calibration_approved). The M086 list
--    (work_order, calc_run, asset, location, pack_record) is restated in full plus one; the no-null-element rule is kept.
-- 2. app.review_task.subject_kind (the M086 unnamed CHECK review_task_subject_kind_check) gains calibration_record: the M086 list (the five
--    plus batch) restated in full plus one, the constraint name kept. ck_review_task_subject (a batch task has batch_ref, every other kind
--    a subject_id) is unchanged and applies to the new kind as to the others. subject_id has no foreign key (polymorphic, M086); that the
--    subject exists in the caller's organization is the service's check, and RLS keeps the task in its organization.
-- The code list ReviewSubjectKinds (Work.Contracts) gains the constant in the same round (spec 3.5; the pack loader reads it, P19).
-- Unchanged: ux_review_task_open_subject (M116), ix_review_task_subject (M244), the triggers (tg_immutable_keys keeps subject_kind
-- immutable, tg_review_task_template_guard, tg_bump_row_version, tg_reject_delete, tg_reject_truncate), RLS (ENABLE and FORCE,
-- ww_tenant_isolation) and the grants (SELECT, INSERT, UPDATE; no DELETE). No SECURITY DEFINER function.
-- Re-runnable: each CHECK is dropped IF EXISTS before it is added.
-- Locks: each CHECK swap is a DROP then ADD NOT VALID (a short ACCESS EXCLUSIVE lock, no scan) then VALIDATE (a scan without rewrite under
-- SHARE UPDATE EXCLUSIVE: reads and writes are not blocked). review_task_template is configuration (tens of rows per organization);
-- review_task grows with reviews (one scan).

ALTER TABLE app.review_task_template DROP CONSTRAINT IF EXISTS ck_review_task_template_subject_kinds;
ALTER TABLE app.review_task_template ADD CONSTRAINT ck_review_task_template_subject_kinds CHECK (
  array_position(subject_kinds, NULL) IS NULL
  AND subject_kinds <@ ARRAY['work_order','calc_run','asset','location','pack_record','calibration_record']::text[]) NOT VALID;
ALTER TABLE app.review_task_template VALIDATE CONSTRAINT ck_review_task_template_subject_kinds;

ALTER TABLE app.review_task DROP CONSTRAINT IF EXISTS review_task_subject_kind_check;
ALTER TABLE app.review_task ADD CONSTRAINT review_task_subject_kind_check CHECK (
  subject_kind IN ('work_order','calc_run','asset','location','pack_record','batch','calibration_record')) NOT VALID;
ALTER TABLE app.review_task VALIDATE CONSTRAINT review_task_subject_kind_check;
