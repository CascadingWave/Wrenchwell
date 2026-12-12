-- M116 (Run 12 round R1, Pack A Safety foundation; Functional Spec Safety R1 sections 2.5, 3.5; Addendum S9, S14, S15; forks F505, F511,
-- F512, F550). Relaxing only (CHECK widenings and a nullable column): M001-M115 and M200-M210 are not edited.
-- 1. app.qualification_requirement.subject_kind widened with document and asset_flag (S9; full list restated: asset_class,
--    work_order_template, checklist_template, permit_template, record_type, document, asset_flag). Both new subjects are named by id
--    (subject_id: the document, or the platform.pack_flag_definition row), so ck_qualification_requirement_subject is unchanged.
-- 2. app.qualification_requirement.check_at widened with start (SAF-35, S15) and checkout (R4, F512) in this one migration; the cardinality
--    cap is raised from 2 to 4 (full list restated: assignment, signing, start, checkout).
--    F505 (block only at signing on a regulated slot) is a loader rule, not a CHECK: block rows already exist for other subjects.
-- 3. app.review_task gains assignee_user_id (a per-person retraining task, F511); assignee_role_id becomes nullable; exactly one of the two
--    is set (ck_review_task_assignee); assignee_user_id is immutable like assignee_role_id. The open-task unique index
--    ux_review_task_open_subject is re-created under the same name (the constraint name the services read) with assignee_user_id added
--    NULLS NOT DISTINCT: a role-assigned task (assignee_user_id null) still de-duplicates per template and subject exactly as before, and
--    one open task per template, subject and person.
-- Locks: the two qualification_requirement CHECKs are re-added NOT VALID then validated (a small table); ALTER COLUMN DROP NOT NULL and ADD
-- COLUMN (catalog-only) on app.review_task; the open-task index is dropped and re-created inside the migration transaction (a short
-- exclusive lock on app.review_task; the table is small: open review tasks of an organization).

-- ---------------------------------------------------------------- 1. and 2. qualification_requirement widenings
ALTER TABLE app.qualification_requirement DROP CONSTRAINT qualification_requirement_subject_kind_check;
ALTER TABLE app.qualification_requirement ADD CONSTRAINT qualification_requirement_subject_kind_check CHECK (subject_kind IN (
  'asset_class','work_order_template','checklist_template','permit_template','record_type','document','asset_flag')) NOT VALID;
ALTER TABLE app.qualification_requirement VALIDATE CONSTRAINT qualification_requirement_subject_kind_check;
ALTER TABLE app.qualification_requirement DROP CONSTRAINT qualification_requirement_check_at_check;
ALTER TABLE app.qualification_requirement ADD CONSTRAINT qualification_requirement_check_at_check CHECK (
  cardinality(check_at) BETWEEN 1 AND 4 AND check_at <@ ARRAY['assignment','signing','start','checkout']::text[]) NOT VALID;
ALTER TABLE app.qualification_requirement VALIDATE CONSTRAINT qualification_requirement_check_at_check;

-- ---------------------------------------------------------------- 3. review_task per-person assignee
ALTER TABLE app.review_task ADD COLUMN assignee_user_id uuid;
ALTER TABLE app.review_task ALTER COLUMN assignee_role_id DROP NOT NULL;
ALTER TABLE app.review_task ADD CONSTRAINT ck_review_task_assignee CHECK (num_nonnulls(assignee_role_id, assignee_user_id) = 1);
ALTER TABLE app.review_task ADD CONSTRAINT fk_review_task_assignee_user_id FOREIGN KEY (org_id, assignee_user_id) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_review_task_assignee_user_id ON app.review_task (org_id, assignee_user_id, state) WHERE assignee_user_id IS NOT NULL;
DROP INDEX app.ux_review_task_open_subject;
CREATE UNIQUE INDEX ux_review_task_open_subject ON app.review_task (org_id, template_id, subject_kind, subject_id, assignee_user_id) NULLS NOT DISTINCT WHERE state = 'open' AND subject_id IS NOT NULL;
CREATE TRIGGER tg_immutable_assignee_user BEFORE UPDATE ON app.review_task FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable('assignee_user_id');
