-- M129 (Run 12 round R6 part A, Pack A Safety: PPE, SDS, retention; SAF-07, SAF-62, SAF-64, SAF-68; Addendum S20, S22, S23; rulings F913,
-- F914, F919). Additive and relaxing only: M001-M128 and M200-M210 are not edited. No new table, no data change.
-- 1. app.part_attachment.revision_label text NULL (1 to 40 characters, not blank) and received_on date NULL (SAF-64): the revision label and
--    the date received of a safety data sheet, recorded by PATCH /parts/{id}/attachments/{attId}/sds-details (inventory.sds.updated). Not
--    immutable (a correction is a new update with its own audit row); app.tg_part_attachment_rules keeps a removed attachment final and a
--    superseded sheet superseded (unchanged).
-- 2. app.part.sds_use_area_ids uuid[] NOT NULL DEFAULT '{}' (SAF-64 AC3): the location nodes where the chemical is used; each element names a
--    location node of the same organization (checked by the service, which answers an unknown and a foreign id alike); no null element, at
--    most 200 areas. The area list GET /inventory/sds/areas/{id} reads it (a GIN index serves the "contains" lookup).
-- 3. rules.retention_acknowledgment.proposal_id DROP NOT NULL (relaxing; SAF-68 AC2/AC3, F913): a holder of retention.acknowledge_floor
--    records the acknowledgment first (POST /records/retention/acknowledgments, status pending, no proposal yet); a later proposal of the same
--    type and period joins it (proposal_id set then). uq_retention_acknowledgment_proposal and ux_retention_acknowledgment_pending are kept
--    (one pending acknowledgment per record type; a null proposal id is distinct).
-- 4. app.review_task.trigger_code text NULL (SAF-62 AC3, F914; SAF-07 AC3): the person's trigger of a pack review (a code of the template's
--    pack trigger_codes, 1 to 60 characters), write-once from the insert (tg_immutable_trigger_code). Its reason is the existing M118
--    trigger_reason (10 to 500 after trimming); a follow-up task of a pack record carries the rule value it was computed from as its reason.
--    ck_review_task_trigger (M118: a reason needs a trigger kind) is relaxed: a reason needs a trigger kind OR a trigger code (restated).
-- 5. app.reminder_log reminder_log_item_type_check + pack_follow_up (the lead reminder of a pack record follow-up task, SAF-07 AC3; the M122
--    list restated in full).
-- Locks: ADD COLUMN nullable, or with a constant default (catalog only, no rewrite); each CHECK is added NOT VALID and validated after (a scan
-- without rewrite under SHARE UPDATE EXCLUSIVE; the ck_review_task_trigger swap takes a short ACCESS EXCLUSIVE lock); DROP NOT NULL is catalog only; the GIN index on app.part is built over a small table; the
-- reminder_log CHECK swap takes a short ACCESS EXCLUSIVE lock (DROP then ADD NOT VALID), validated after.

-- ---------------------------------------------------------------- 1. part_attachment revision label and date received
ALTER TABLE app.part_attachment ADD COLUMN revision_label text;
ALTER TABLE app.part_attachment ADD COLUMN received_on date;
ALTER TABLE app.part_attachment ADD CONSTRAINT ck_part_attachment_revision_label CHECK (
  revision_label IS NULL OR (char_length(revision_label) <= 40 AND char_length(btrim(revision_label)) BETWEEN 1 AND 40)) NOT VALID;
ALTER TABLE app.part_attachment VALIDATE CONSTRAINT ck_part_attachment_revision_label;

-- ---------------------------------------------------------------- 2. part use areas
ALTER TABLE app.part ADD COLUMN sds_use_area_ids uuid[] DEFAULT '{}'::uuid[] NOT NULL;
ALTER TABLE app.part ADD CONSTRAINT ck_part_sds_use_area_ids CHECK (
  array_position(sds_use_area_ids, NULL) IS NULL AND cardinality(sds_use_area_ids) <= 200) NOT VALID;
ALTER TABLE app.part VALIDATE CONSTRAINT ck_part_sds_use_area_ids;
CREATE INDEX ix_part_sds_use_area_ids ON app.part USING gin (sds_use_area_ids);

-- ---------------------------------------------------------------- 3. retention_acknowledgment before its proposal
ALTER TABLE rules.retention_acknowledgment ALTER COLUMN proposal_id DROP NOT NULL;

-- ---------------------------------------------------------------- 4. review_task trigger code and reason
ALTER TABLE app.review_task ADD COLUMN trigger_code text;
ALTER TABLE app.review_task ADD CONSTRAINT ck_review_task_trigger_code CHECK (
  trigger_code IS NULL OR (char_length(trigger_code) BETWEEN 1 AND 60 AND trigger_code ~ '^[a-z][a-z0-9_.]*$')) NOT VALID;
ALTER TABLE app.review_task VALIDATE CONSTRAINT ck_review_task_trigger_code;
ALTER TABLE app.review_task DROP CONSTRAINT ck_review_task_trigger;
ALTER TABLE app.review_task ADD CONSTRAINT ck_review_task_trigger CHECK (trigger_kind IS NOT NULL OR trigger_code IS NOT NULL OR trigger_reason IS NULL) NOT VALID;
ALTER TABLE app.review_task VALIDATE CONSTRAINT ck_review_task_trigger;
CREATE TRIGGER tg_immutable_trigger_code BEFORE UPDATE ON app.review_task FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable('trigger_code');

-- ---------------------------------------------------------------- 5. reminder_log item type
ALTER TABLE app.reminder_log DROP CONSTRAINT reminder_log_item_type_check;
ALTER TABLE app.reminder_log ADD CONSTRAINT reminder_log_item_type_check CHECK (
  item_type IN ('pm_instance','pm_cycle','clock','inspection','vendor_insurance_certificate','stock_lot','calibration_record','clock_hours_warning','clock_escalation','qualification',
                'work_order_permit','controlled_document','derived_validity','timed_entry','procedure_pin','permit_program_review','no_eligible_inspector','pack_follow_up')) NOT VALID;
ALTER TABLE app.reminder_log VALIDATE CONSTRAINT reminder_log_item_type_check;
