-- M123 (Run 12 round R3, Pack A Safety periodic inspection; Functional Spec Safety R3 sections 2, 3.1, 3.3; Addendum S11, S22, S27; SAF-25,
-- SAF-26). Additive and relaxing only: M001-M122 and M200-M210 are not edited. No new table.
-- 1. app.review_task_template.assignee_role_template text NULL: a pack review template names the role TEMPLATE whose holders at the task's
--    site do the review (S22: each person's role-template instance is its own app.role row, so no single role id covers the site's Safety
--    Coordinators). assignee_role_id becomes nullable; exactly one of the two is set (ck_review_task_template_assignee). The code shape is
--    the role template code (^[a-z][a-z0-9_]{1,59}$).
-- 2. app.review_task.assignee_role_template text NULL: the task's copy of its template's role template (write-once from insert, like
--    assignee_role_id and assignee_user_id). ck_review_task_assignee (M116: exactly one of assignee_role_id, assignee_user_id) is restated
--    over the three columns under the same name (the constraint name the services read). The open-task index ux_review_task_open_subject
--    (M116) is unchanged: a role-template task has assignee_user_id null like a role task, so one open task per (org, template, subject).
-- 3. app.signature_slot_rule excluded_sets CHECK gains record_creator (SAF-26-AC3: the approver of a marker differs from the person who
--    marked the procedure; the list restated in full).
-- Locks: ADD COLUMN nullable (catalog-only, no rewrite) on app.review_task_template and app.review_task; DROP NOT NULL is catalog-only; the
-- CHECKs are added NOT VALID and validated after (a scan without rewrite under SHARE UPDATE EXCLUSIVE); the excluded_sets CHECK swap takes a
-- short ACCESS EXCLUSIVE lock on app.signature_slot_rule (a small table of pack data).

-- ---------------------------------------------------------------- 1. review_task_template.assignee_role_template
ALTER TABLE app.review_task_template ADD COLUMN assignee_role_template text;
ALTER TABLE app.review_task_template ADD CONSTRAINT ck_review_task_template_assignee_role_template CHECK (
  assignee_role_template IS NULL OR assignee_role_template ~ '^[a-z][a-z0-9_]{1,59}$') NOT VALID;
ALTER TABLE app.review_task_template VALIDATE CONSTRAINT ck_review_task_template_assignee_role_template;
ALTER TABLE app.review_task_template ALTER COLUMN assignee_role_id DROP NOT NULL;
ALTER TABLE app.review_task_template ADD CONSTRAINT ck_review_task_template_assignee CHECK (num_nonnulls(assignee_role_id, assignee_role_template) = 1) NOT VALID;
ALTER TABLE app.review_task_template VALIDATE CONSTRAINT ck_review_task_template_assignee;

-- ---------------------------------------------------------------- 2. review_task.assignee_role_template
ALTER TABLE app.review_task ADD COLUMN assignee_role_template text;
ALTER TABLE app.review_task ADD CONSTRAINT ck_review_task_assignee_role_template CHECK (
  assignee_role_template IS NULL OR assignee_role_template ~ '^[a-z][a-z0-9_]{1,59}$') NOT VALID;
ALTER TABLE app.review_task VALIDATE CONSTRAINT ck_review_task_assignee_role_template;
ALTER TABLE app.review_task DROP CONSTRAINT ck_review_task_assignee;
ALTER TABLE app.review_task ADD CONSTRAINT ck_review_task_assignee CHECK (num_nonnulls(assignee_role_id, assignee_user_id, assignee_role_template) = 1) NOT VALID;
ALTER TABLE app.review_task VALIDATE CONSTRAINT ck_review_task_assignee;
CREATE INDEX ix_review_task_assignee_role_template ON app.review_task (org_id, assignee_role_template, state) WHERE assignee_role_template IS NOT NULL;
CREATE TRIGGER tg_immutable_assignee_role_template BEFORE UPDATE ON app.review_task FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable('assignee_role_template');

-- ---------------------------------------------------------------- 3. signature_slot_rule excluded_sets + record_creator
ALTER TABLE app.signature_slot_rule DROP CONSTRAINT signature_slot_rule_excluded_sets_check;
ALTER TABLE app.signature_slot_rule ADD CONSTRAINT signature_slot_rule_excluded_sets_check CHECK (
  excluded_sets <@ ARRAY['performer','earlier_signer','procedure_user','record_creator']::text[]) NOT VALID;
ALTER TABLE app.signature_slot_rule VALIDATE CONSTRAINT signature_slot_rule_excluded_sets_check;
