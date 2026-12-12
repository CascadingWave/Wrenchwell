-- M122 (Run 12 round R3, Pack A Safety periodic inspection; Functional Spec Safety R3 section 2; Addendum S11, S13, S36; SAF-26, SAF-27, SAF-29).
-- Additive and relaxing only: M001-M121 and M200-M210 are not edited. No new table.
-- 1. app.signature_slot_rule.allow_after_lock boolean NOT NULL DEFAULT false (S36): pack data on a slot rule letting the roster acknowledge
--    the slot after the record is locked by its final signature (SAF-29, absent authorized employees). It never allows an edit: the locked
--    record's fields, title, asset and lock columns stay refused by tg_b_pack_record_lock (WW001 ck_pack_record_locked, M114) and a closed
--    regulated record by tg_a_pack_record_guard (ck_pack_record_sealed, M089); a signature row never changes (M089). The database never
--    refused a signature insert after the lock (the refusal is RecordSigning's 409 record_locked), so no trigger is re-created here; the
--    column is frozen with the rest of the rule by tg_a_signature_slot_rule_frozen (M095: only effective_to changes, a new rule row is the
--    change).
-- 2. app.review_task_template.renews_on_complete boolean NOT NULL DEFAULT false: the successor task (and its clock) after a certified
--    inspection. PEN-10 (M086) creates tasks only from events or by hand; completing a task never starts a successor
--    (ReviewTaskService.CompleteAsync), so the flag is needed (the spec's "dropped if PEN-10 already creates successors" does not apply).
-- 3. app.review_task.triggered_by_event text NULL and triggered_by_ref uuid NULL (SAF-26 use trigger): the code of the use that created the
--    task (lockout record opened, work order pinned) and the record of that use (polymorphic, no foreign key, as source_event_ref). A
--    reference only with its event (ck_review_task_triggered_by); the event 1 to 120 characters (ck_review_task_triggered_by_event, the
--    create_on_event_code bound); both write-once from insert (tg_immutable_triggered_by, WW003). The open-task index ux_review_task_open_subject
--    (M116: org_id, template_id, subject_kind, subject_id, assignee_user_id NULLS NOT DISTINCT WHERE open) already deduplicates role-assigned
--    tasks per (org, template, subject): not changed.
-- 4. app.reminder_log reminder_log_item_type_check + no_eligible_inspector (SAF-27 early warning; the M120 list restated in full).
-- Reused, not changed: the pack_record_link kind 'inspection' (M113; PackRecordLinksEntries resolves it against app.inspection_record and
-- app.inspection_instance) is the spec's inspection_record; the inspection clock hangs from the review task (work_order_clock subject_kind
-- review_task, M085), so ck_work_order_clock_subject_kind gains no pack_record.
-- Locks: ADD COLUMN with a constant default or nullable (catalog-only, no rewrite) on app.signature_slot_rule, app.review_task_template and
-- app.review_task; the CHECKs on app.review_task are added NOT VALID then validated (every existing row has nulls); the reminder_log CHECK
-- swap is added NOT VALID and validated after (a short ACCESS EXCLUSIVE lock, a scan without rewrite).

-- ---------------------------------------------------------------- 1. signature_slot_rule.allow_after_lock
ALTER TABLE app.signature_slot_rule ADD COLUMN allow_after_lock boolean DEFAULT false NOT NULL;

-- ---------------------------------------------------------------- 2. review_task_template.renews_on_complete
ALTER TABLE app.review_task_template ADD COLUMN renews_on_complete boolean DEFAULT false NOT NULL;

-- ---------------------------------------------------------------- 3. review_task triggered_by
ALTER TABLE app.review_task ADD COLUMN triggered_by_event text;
ALTER TABLE app.review_task ADD COLUMN triggered_by_ref uuid;
ALTER TABLE app.review_task ADD CONSTRAINT ck_review_task_triggered_by_event CHECK (
  triggered_by_event IS NULL OR char_length(btrim(triggered_by_event)) BETWEEN 1 AND 120) NOT VALID;
ALTER TABLE app.review_task VALIDATE CONSTRAINT ck_review_task_triggered_by_event;
ALTER TABLE app.review_task ADD CONSTRAINT ck_review_task_triggered_by CHECK (triggered_by_event IS NOT NULL OR triggered_by_ref IS NULL) NOT VALID;
ALTER TABLE app.review_task VALIDATE CONSTRAINT ck_review_task_triggered_by;
CREATE TRIGGER tg_immutable_triggered_by BEFORE UPDATE ON app.review_task FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable('triggered_by_event', 'triggered_by_ref');

-- ---------------------------------------------------------------- 4. reminder_log item type
ALTER TABLE app.reminder_log DROP CONSTRAINT reminder_log_item_type_check;
ALTER TABLE app.reminder_log ADD CONSTRAINT reminder_log_item_type_check CHECK (
  item_type IN ('pm_instance','pm_cycle','clock','inspection','vendor_insurance_certificate','stock_lot','calibration_record','clock_hours_warning','clock_escalation','qualification',
                'work_order_permit','controlled_document','derived_validity','timed_entry','procedure_pin','permit_program_review','no_eligible_inspector')) NOT VALID;
ALTER TABLE app.reminder_log VALIDATE CONSTRAINT reminder_log_item_type_check;
