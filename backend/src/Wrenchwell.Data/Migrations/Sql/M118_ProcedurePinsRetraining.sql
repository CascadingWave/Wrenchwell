-- M118 (Run 12 round R1d, the procedure library and training; Functional Spec Safety R1 sections 2.5, 3.4, 3.5; Addendum S6, S8, S9; forks
-- F515, F518, F519, F511, F602 to F607). Additive or relaxing only: M001-M117 and M200-M210 are not edited.
-- 1. app.work_order_safety_item gains document_id (F519, SAF-20 design): the lockout/tagout item a work order gets at creation for a
--    procedure linked to its asset names the procedure document and has no pinned revision yet ("will be pinned when you acknowledge");
--    the acknowledgment moves document_revision_id to the revision in force. A loto item only (ck_work_order_safety_item_document); the
--    document of an item never changes (write-once once set). The origin CHECK is widened with procedure_link (full list restated:
--    template, asset_class, planner, procedure_link).
-- 2. tg_document_revision_frozen is re-created (F518 kept, F603): effective_date joins the columns writable only while the revision is a
--    draft, so the approval UPDATE (old state draft) stamps the approval's site-local date as the effective date of a procedure revision;
--    everything the M115 function froze stays frozen.
-- 3. app.review_task gains due_on, trigger_kind and trigger_reason (F511, SAF-21): a retraining task is due on a date, and says why it
--    exists (revision_approved, or a manual job_assignment_change, hazard_change or other with a reason of 10 to 500 characters).
-- 4. app.reminder_log.item_type gains procedure_pin (SAF-20-AC2): the supervisor notice of a newer approved revision on a started work order
--    is claimed before it is sent, once per work order, revision and recipient (the fourteen values of M100 restated).
-- 6. app.document_revision refuses every DELETE statement for every role (tg_reject_delete, statement level, WW002; SAF-19-AC3): a revision
--    is superseded, never deleted (no delete path exists in code; document_revision is not purgeable).
-- 5. app.tg_pack_record_lock is re-created (F515, F604): the header record of a procedure revision is locked by the revision's approval
--    signature (subject document_revision, S6), so the lock may also name a signature of the revision the header is linked to by its open
--    pack_record_link of kind document_revision; everything else of the M114 function is unchanged (a lock never at create, a locked record
--    never changes its fields, title, asset or lock columns, locked_at is the database clock).
-- Locks: ADD COLUMN (nullable, catalog-only) on app.work_order_safety_item and app.review_task; the CHECKs are re-added NOT VALID then
-- validated (a scan under SHARE UPDATE EXCLUSIVE); CREATE OR REPLACE FUNCTION; new triggers and indexes.

-- ---------------------------------------------------------------- 1. work_order_safety_item: the procedure of an unpinned loto item
ALTER TABLE app.work_order_safety_item ADD COLUMN document_id uuid;
ALTER TABLE app.work_order_safety_item ADD CONSTRAINT fk_work_order_safety_item_document_id FOREIGN KEY (org_id, document_id) REFERENCES app.document (org_id, id);
ALTER TABLE app.work_order_safety_item ADD CONSTRAINT ck_work_order_safety_item_document CHECK (document_id IS NULL OR kind = 'loto');
CREATE INDEX ix_work_order_safety_item_document_id ON app.work_order_safety_item (org_id, document_id) WHERE document_id IS NOT NULL;
ALTER TABLE app.work_order_safety_item DROP CONSTRAINT work_order_safety_item_origin_check;
ALTER TABLE app.work_order_safety_item ADD CONSTRAINT work_order_safety_item_origin_check CHECK (origin IN ('template','asset_class','planner','procedure_link')) NOT VALID;
ALTER TABLE app.work_order_safety_item VALIDATE CONSTRAINT work_order_safety_item_origin_check;
CREATE TRIGGER tg_c_work_order_safety_item_document_write_once BEFORE UPDATE ON app.work_order_safety_item FOR EACH ROW EXECUTE FUNCTION app.tg_r3_write_once('document_id');

-- ---------------------------------------------------------------- 2. document_revision: the effective date set at approval
CREATE OR REPLACE FUNCTION app.tg_document_revision_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  keep text[] := ARRAY['state','superseded_at','approved_by','approved_at','updated_at','updated_by','row_version'];
  draft_only text[] := ARRAY['minor_edit','retraining_waived_reason','retraining_waived_by','retraining_waived_at','effective_date'];
BEGIN
  IF (to_jsonb(NEW) - keep - draft_only) IS DISTINCT FROM (to_jsonb(OLD) - keep - draft_only) THEN
    RAISE EXCEPTION 'document revision %: the content of a revision is frozen (a correction is a new revision)', OLD.id USING ERRCODE = 'WW001', CONSTRAINT = 'tg_document_revision_frozen';
  END IF;
  IF OLD.state <> 'draft' AND (NEW.minor_edit IS DISTINCT FROM OLD.minor_edit OR NEW.retraining_waived_reason IS DISTINCT FROM OLD.retraining_waived_reason
                               OR NEW.retraining_waived_by IS DISTINCT FROM OLD.retraining_waived_by OR NEW.retraining_waived_at IS DISTINCT FROM OLD.retraining_waived_at
                               OR NEW.effective_date IS DISTINCT FROM OLD.effective_date) THEN
    RAISE EXCEPTION 'document revision %: the minor edit mark, the retraining waiver and the effective date are set only before approval', OLD.id USING ERRCODE = 'WW001', CONSTRAINT = 'tg_document_revision_frozen';
  END IF;
  IF OLD.state = 'superseded' AND (NEW.state <> 'superseded' OR NEW.superseded_at IS DISTINCT FROM OLD.superseded_at
                                   OR NEW.approved_by IS DISTINCT FROM OLD.approved_by OR NEW.approved_at IS DISTINCT FROM OLD.approved_at) THEN
    RAISE EXCEPTION 'document revision % is superseded and never changes', OLD.id USING ERRCODE = 'WW001', CONSTRAINT = 'tg_document_revision_frozen';
  END IF;
  IF OLD.state = 'approved' AND (NEW.state NOT IN ('approved','superseded') OR NEW.approved_by IS DISTINCT FROM OLD.approved_by OR NEW.approved_at IS DISTINCT FROM OLD.approved_at) THEN
    RAISE EXCEPTION 'document revision % is approved and frozen', OLD.id USING ERRCODE = 'WW001', CONSTRAINT = 'tg_document_revision_frozen';
  END IF;
  RETURN NEW;
END $$;

-- ---------------------------------------------------------------- 3. review_task: due date and trigger of a retraining task
ALTER TABLE app.review_task ADD COLUMN due_on date;
ALTER TABLE app.review_task ADD COLUMN trigger_kind text CONSTRAINT ck_review_task_trigger_kind CHECK (trigger_kind IS NULL OR trigger_kind IN ('revision_approved','job_assignment_change','hazard_change','other'));
ALTER TABLE app.review_task ADD COLUMN trigger_reason text CONSTRAINT ck_review_task_trigger_reason CHECK (trigger_reason IS NULL OR char_length(btrim(trigger_reason)) BETWEEN 10 AND 500);
ALTER TABLE app.review_task ADD CONSTRAINT ck_review_task_trigger CHECK (trigger_kind IS NOT NULL OR trigger_reason IS NULL);
CREATE INDEX ix_review_task_trigger_kind ON app.review_task (org_id, trigger_kind, state) WHERE trigger_kind IS NOT NULL;

-- ---------------------------------------------------------------- 4. reminder_log: the procedure pin notice
ALTER TABLE app.reminder_log DROP CONSTRAINT reminder_log_item_type_check;
ALTER TABLE app.reminder_log ADD CONSTRAINT reminder_log_item_type_check CHECK (
  item_type IN ('pm_instance','pm_cycle','clock','inspection','vendor_insurance_certificate','stock_lot','calibration_record','clock_hours_warning','clock_escalation','qualification',
                'work_order_permit','controlled_document','derived_validity','timed_entry','procedure_pin')) NOT VALID;
ALTER TABLE app.reminder_log VALIDATE CONSTRAINT reminder_log_item_type_check;

-- ---------------------------------------------------------------- 5. pack_record lock by a revision approval signature
CREATE OR REPLACE FUNCTION app.tg_pack_record_lock() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF TG_OP = 'INSERT' THEN
    IF NEW.locked_at IS NOT NULL THEN
      RAISE EXCEPTION 'pack record %: a record is locked by its final signature, never at create', NEW.id USING ERRCODE = 'WW001', CONSTRAINT = 'ck_pack_record_locked';
    END IF;
    RETURN NEW;
  END IF;
  IF OLD.locked_at IS NOT NULL THEN
    IF NEW.fields IS DISTINCT FROM OLD.fields OR NEW.title IS DISTINCT FROM OLD.title OR NEW.asset_id IS DISTINCT FROM OLD.asset_id
       OR NEW.locked_at IS DISTINCT FROM OLD.locked_at OR NEW.locked_by_signature_id IS DISTINCT FROM OLD.locked_by_signature_id THEN
      RAISE EXCEPTION 'pack record % is locked by its signature; a correction is an addendum', OLD.id USING ERRCODE = 'WW001', CONSTRAINT = 'ck_pack_record_locked';
    END IF;
    RETURN NEW;
  END IF;
  IF NEW.locked_at IS NOT NULL THEN
    IF NEW.org_id IS NOT DISTINCT FROM NULLIF(current_setting('app.org_id', true), '')::uuid
       AND abs(extract(epoch FROM (NEW.locked_at - clock_timestamp()))) > 120 THEN
      RAISE EXCEPTION 'pack record %: locked_at must be the database clock of the locking', NEW.id USING ERRCODE = 'check_violation';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM app.record_signature s WHERE s.org_id = NEW.org_id AND s.id = NEW.locked_by_signature_id
                     AND (s.pack_record_id = NEW.id
                          OR (s.document_revision_id IS NOT NULL AND EXISTS (SELECT 1 FROM app.pack_record_link l
                                WHERE l.org_id = NEW.org_id AND l.pack_record_id = NEW.id AND l.link_kind = 'document_revision'
                                  AND l.target_id = s.document_revision_id AND l.ended_at IS NULL)))) THEN
      RAISE EXCEPTION 'pack record %: the lock names a signature of another record', NEW.id USING ERRCODE = 'WW001', CONSTRAINT = 'ck_pack_record_locked';
    END IF;
  END IF;
  RETURN NEW;
END $$;

-- ---------------------------------------------------------------- 6. document_revision: never deleted
-- a statement trigger: it refuses the DELETE even when row-level security hides every row from the role issuing it (the table owner included)
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.document_revision FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_delete();
