-- M216 (Run 13 round R2, Pack B Fleet DVIR; Functional Spec Fleet R2 section 2 rows 28, 31, 34; Addendum FL10, FL11, FL13; rulings
-- F1218, F1222). Additive and relaxing only: M001-M130 and M200-M215 are not edited. No new table, no data change.
-- 1. app.certification (M095, append-only: tg_a_certification_frozen refuses every UPDATE and DELETE, unchanged):
--    a. linked_work_order_id uuid NULL (row 28): the work order the repair certification of a DVIR defect names (FK app.work_order
--       (org_id, id), indexed where set). Written at insert, so frozen with the row.
--    b. reason RELAXED (row 28, FLT-28): M095 made reason NOT NULL with the implicit column CHECK certification_reason_check (3 to 2000
--       trimmed). Only the outcome repair_unnecessary needs a reason now: NOT NULL is dropped and certification_reason_check is dropped
--       and re-added under its own name (the M075 / M099 / M130 pattern): a given reason is 3 to 2000 trimmed; repair_unnecessary carries
--       one; certified and not_certified may carry none. Every existing row carries a reason, so the validation passes and nothing is
--       rewritten.
--    c. subject_type NOT changed: M099 already widened certification_subject_type_check with 'hold' (asset, pack_record, work_order,
--       location, hold); the Run 9 R5 hold certification stores subject_type 'hold' and subject_id the hold id (SigningContracts
--       SubjectTypes, Holds.cs).
-- 2. app.work_request (M033, M130; row 34, FL11): the status converted_to_record (a request a person converted to a pack record, the DVIR
--    of request intake) joins the three status CHECKs, each list restated in full (the twelve earlier codes kept, M130). The existing
--    converted_pack_record_id (M130) holds the record: ck_work_request_converted_record, a converted_to_record request carries its record;
--    ck_work_request_converted_once (M130, unchanged) keeps a request converting to a work order or to a pack record, never both, and
--    ux_work_request_converted_pack_record_id (M130, unchanged) keeps one request per record. The history transition reuses convert. A
--    request converted to a record is frozen like a converted_to_incident request (app.tg_request_record_freeze: no status change, only the
--    link columns; the M130 tg_request_incident_freeze and the M077 tg_request_snapshot_freeze are not replaced). The purge guard is NOT
--    widened (M035 tg_request_purge_terminal): a request converted to a record is not purgeable (conservative, as M130 for incidents).
-- 3. app.record_signature (M089, M095, M099, M115; row 31): no existing column can name a pack record entry (subject columns pack_record_id,
--    certification_id, work_order_permit_id, document_revision_id), so entry_id uuid NULL is added for the signature of an entry (the DVIR
--    driver_review entry). An entry signature is a pack_record signature (subject_kind pack_record, pack_record_id set, so
--    ck_record_signature_subject is unchanged and the record_signature retention follows the record as before) that also names the entry:
--    fk_record_signature_entry_id (org_id, pack_record_id, entry_id) -> app.pack_record_entry (org_id, pack_record_id, id) (the M113
--    uq_pack_record_entry_record_id key), so the entry is an entry of the same record. ck_record_signature_entry: an entry signature is a
--    pack_record subject with no slot_no (the record slots ux_record_signature_single_slot and ux_record_signature_group_signer of M095
--    stay the record's own; an entry signature names its rule by slot_rule_id). ux_record_signature_entry: one signature per entry (two
--    concurrent signatures of one entry, one wins, the other 23505 -> 409). The table stays append-only (tg_a_record_signature_frozen).
-- Locks: ADD COLUMN nullable, no default (catalog only, no rewrite); ALTER COLUMN DROP NOT NULL (catalog only); each CHECK and FK is added
-- NOT VALID and validated after (a scan without rewrite under SHARE UPDATE EXCLUSIVE); each restated CHECK is a DROP then ADD NOT VALID (a
-- short ACCESS EXCLUSIVE lock on app.certification, app.work_request and app.request_status_history); the indexes are partial (rows with a
-- value only, none today); CREATE TRIGGER takes a short SHARE ROW EXCLUSIVE lock on app.work_request.

-- ---------------------------------------------------------------- 1a. certification linked work order
ALTER TABLE app.certification ADD COLUMN linked_work_order_id uuid;
ALTER TABLE app.certification ADD CONSTRAINT fk_certification_linked_work_order_id FOREIGN KEY (org_id, linked_work_order_id)
  REFERENCES app.work_order (org_id, id) NOT VALID;
ALTER TABLE app.certification VALIDATE CONSTRAINT fk_certification_linked_work_order_id;
CREATE INDEX ix_certification_linked_work_order_id ON app.certification (org_id, linked_work_order_id) WHERE linked_work_order_id IS NOT NULL;

-- ---------------------------------------------------------------- 1b. certification reason relaxed (repair_unnecessary only)
ALTER TABLE app.certification ALTER COLUMN reason DROP NOT NULL;
ALTER TABLE app.certification DROP CONSTRAINT certification_reason_check;
ALTER TABLE app.certification ADD CONSTRAINT certification_reason_check CHECK (
  (reason IS NULL OR char_length(btrim(reason)) BETWEEN 3 AND 2000) AND (outcome <> 'repair_unnecessary' OR reason IS NOT NULL)) NOT VALID;
ALTER TABLE app.certification VALIDATE CONSTRAINT certification_reason_check;

-- ---------------------------------------------------------------- 2. work_request converted to a record
ALTER TABLE app.work_request DROP CONSTRAINT work_request_status_check;
ALTER TABLE app.work_request ADD CONSTRAINT work_request_status_check CHECK (
  status IN ('awaiting_confirmation','held','new','in_review','needs_information','pending_second_review','converted','declined','duplicate','spam','withdrawn',
             'converted_to_incident','converted_to_record')) NOT VALID;
ALTER TABLE app.work_request VALIDATE CONSTRAINT work_request_status_check;
ALTER TABLE app.work_request ADD CONSTRAINT ck_work_request_converted_record CHECK (status <> 'converted_to_record' OR converted_pack_record_id IS NOT NULL) NOT VALID;
ALTER TABLE app.work_request VALIDATE CONSTRAINT ck_work_request_converted_record;

ALTER TABLE app.request_status_history DROP CONSTRAINT request_status_history_from_status_check;
ALTER TABLE app.request_status_history ADD CONSTRAINT request_status_history_from_status_check CHECK (
  from_status IS NULL OR from_status IN ('awaiting_confirmation','held','new','in_review','needs_information','pending_second_review','converted','declined','duplicate','spam',
                                         'withdrawn','converted_to_incident','converted_to_record')) NOT VALID;
ALTER TABLE app.request_status_history VALIDATE CONSTRAINT request_status_history_from_status_check;
ALTER TABLE app.request_status_history DROP CONSTRAINT request_status_history_to_status_check;
ALTER TABLE app.request_status_history ADD CONSTRAINT request_status_history_to_status_check CHECK (
  to_status IN ('awaiting_confirmation','held','new','in_review','needs_information','pending_second_review','converted','declined','duplicate','spam','withdrawn',
                'converted_to_incident','converted_to_record')) NOT VALID;
ALTER TABLE app.request_status_history VALIDATE CONSTRAINT request_status_history_to_status_check;

-- a request converted to a record is frozen like a request converted to an incident (M130): it never changes status again and only its
-- link columns may change
CREATE FUNCTION app.tg_request_record_freeze() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  link_cols text[] := ARRAY['duplicate_of_request_id','duplicate_of_work_order_id','row_version','updated_at','updated_by'];
BEGIN
  IF OLD.status = 'converted_to_record' THEN
    IF NEW.status IS DISTINCT FROM OLD.status THEN
      RAISE EXCEPTION 'request % is % and cannot move to %', OLD.reference_code, OLD.status, NEW.status USING ERRCODE = 'WW001';
    END IF;
    IF (to_jsonb(NEW) - link_cols) IS DISTINCT FROM (to_jsonb(OLD) - link_cols) THEN
      RAISE EXCEPTION 'request % is %; only its link columns may change', OLD.reference_code, OLD.status USING ERRCODE = 'WW001';
    END IF;
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_request_record_freeze BEFORE UPDATE ON app.work_request FOR EACH ROW EXECUTE FUNCTION app.tg_request_record_freeze();

-- ---------------------------------------------------------------- 3. record_signature of a pack record entry
ALTER TABLE app.record_signature ADD COLUMN entry_id uuid;
ALTER TABLE app.record_signature ADD CONSTRAINT ck_record_signature_entry CHECK (
  entry_id IS NULL OR (subject_kind = 'pack_record' AND pack_record_id IS NOT NULL AND slot_no IS NULL)) NOT VALID;
ALTER TABLE app.record_signature VALIDATE CONSTRAINT ck_record_signature_entry;
ALTER TABLE app.record_signature ADD CONSTRAINT fk_record_signature_entry_id FOREIGN KEY (org_id, pack_record_id, entry_id)
  REFERENCES app.pack_record_entry (org_id, pack_record_id, id) NOT VALID;
ALTER TABLE app.record_signature VALIDATE CONSTRAINT fk_record_signature_entry_id;
CREATE UNIQUE INDEX ux_record_signature_entry ON app.record_signature (org_id, entry_id) WHERE entry_id IS NOT NULL;
