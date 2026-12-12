-- M239 (Run 14 round R4, the recorded extension of a clock; Functional Spec Refrigerant R4 sections 2.4 (M253), 3.3 and 4.8; REF-46;
-- Addendum RR16, RC16). The spec's proposed number M253 is taken as M239 (RC16). Additive or relaxing only: M001-M130 and M200-M238 are
-- not edited. No new table, no data change (existing rows get null in each new column and keep their status, which every CHECK holds).
-- app.work_order_clock_extension (M046, M085) gains the RECORDED path (RR16): the due date of a regulated clock moves because the customer
-- recorded an on-time submission within the cap; there is NO approver (never "approved"), and the core requested > approved flow that
-- needs a second person is not used.
-- 1. Disclosed relaxation (the M117 pattern: DROP, ADD NOT VALID, VALIDATE under the same name): work_order_clock_extension_status_check
--    gains 'recorded'. Every existing row keeps its status; the only new admission is a recorded row, which needs the new columns.
-- 2. source_pack_record_id uuid NULL (FK (org_id, source_pack_record_id) app.pack_record): the extension request record whose submission
--    moved the due; submitted_on date NULL: the customer-entered submission date; request_clock_id uuid NULL (FK (org_id,
--    request_clock_id) app.work_order_clock): the request window clock the submission was judged against (its due not before
--    submitted_on, checked by ApplyRecordedExtensionAsync); cap_local_date date NULL: the cap the new due was checked against (spec 4.8
--    capLocalDate?; a disclosed fork: the spec lists the argument, not the column, and the cap used is kept on the row for the audit).
-- 3. ck_work_order_clock_extension_recorded: a recorded row has the source record and the submission date, no approver and no decision
--    reason; only a recorded row carries the four new columns; a new due is not after the cap; the request clock is another clock.
--    The M046 decision CHECK (status requested = decided_at null) still holds: decided_at of a recorded row is the recording instant.
-- 4. tg_work_order_clock_extension_recorded_stamp (BEFORE INSERT): a recorded row's requested_at and decided_at are the database clock
--    whatever the client sent (spec 10). A row of another organization than the context is left to the policy (K520).
-- A recorded row is final at insert: tg_work_order_clock_extension_frozen (M046, unchanged) refuses every UPDATE of a row whose status is
-- not requested (WW001) and never lets a requested row become recorded. ww_app keeps SELECT, INSERT, UPDATE (no DELETE grant;
-- tg_reject_delete stands).
-- Locks: the status CHECK swap takes a short ACCESS EXCLUSIVE lock (DROP then ADD NOT VALID), validated after; ADD COLUMN nullable (catalog
-- only); the FKs and the CHECK added NOT VALID then validated (scans without rewrite); the partial indexes are empty at build.

-- ---------------------------------------------------------------- 1. status recorded (relaxing, disclosed)
ALTER TABLE app.work_order_clock_extension DROP CONSTRAINT work_order_clock_extension_status_check;
ALTER TABLE app.work_order_clock_extension ADD CONSTRAINT work_order_clock_extension_status_check CHECK (
  status IN ('requested','approved','refused','withdrawn','recorded')) NOT VALID;
ALTER TABLE app.work_order_clock_extension VALIDATE CONSTRAINT work_order_clock_extension_status_check;

-- ---------------------------------------------------------------- 2. columns and keys
ALTER TABLE app.work_order_clock_extension ADD COLUMN source_pack_record_id uuid;
ALTER TABLE app.work_order_clock_extension ADD COLUMN submitted_on date;
ALTER TABLE app.work_order_clock_extension ADD COLUMN request_clock_id uuid;
ALTER TABLE app.work_order_clock_extension ADD COLUMN cap_local_date date;
ALTER TABLE app.work_order_clock_extension ADD CONSTRAINT fk_work_order_clock_extension_source_pack_record_id FOREIGN KEY (org_id, source_pack_record_id)
  REFERENCES app.pack_record (org_id, id) NOT VALID;
ALTER TABLE app.work_order_clock_extension VALIDATE CONSTRAINT fk_work_order_clock_extension_source_pack_record_id;
ALTER TABLE app.work_order_clock_extension ADD CONSTRAINT fk_work_order_clock_extension_request_clock_id FOREIGN KEY (org_id, request_clock_id)
  REFERENCES app.work_order_clock (org_id, id) NOT VALID;
ALTER TABLE app.work_order_clock_extension VALIDATE CONSTRAINT fk_work_order_clock_extension_request_clock_id;
CREATE INDEX ix_work_order_clock_extension_source_pack_record_id ON app.work_order_clock_extension (org_id, source_pack_record_id) WHERE source_pack_record_id IS NOT NULL;
CREATE INDEX ix_work_order_clock_extension_request_clock_id ON app.work_order_clock_extension (org_id, request_clock_id) WHERE request_clock_id IS NOT NULL;

-- ---------------------------------------------------------------- 3. the recorded shape
ALTER TABLE app.work_order_clock_extension ADD CONSTRAINT ck_work_order_clock_extension_recorded CHECK (
  (status = 'recorded') = (source_pack_record_id IS NOT NULL AND submitted_on IS NOT NULL)
  AND (status = 'recorded' OR (request_clock_id IS NULL AND cap_local_date IS NULL))
  AND (status <> 'recorded' OR (decided_by IS NULL AND decision_reason IS NULL))
  AND (cap_local_date IS NULL OR new_due_local_date <= cap_local_date)
  AND (request_clock_id IS NULL OR request_clock_id <> clock_id)) NOT VALID;
ALTER TABLE app.work_order_clock_extension VALIDATE CONSTRAINT ck_work_order_clock_extension_recorded;

-- ---------------------------------------------------------------- 4. the database clock on a recorded row
CREATE FUNCTION app.tg_work_order_clock_extension_recorded_stamp() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.org_id IS DISTINCT FROM NULLIF(current_setting('app.org_id', true), '')::uuid THEN
    RETURN NEW;
  END IF;
  IF NEW.status = 'recorded' THEN
    NEW.requested_at := now();
    NEW.decided_at := now();
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_work_order_clock_extension_recorded_stamp BEFORE INSERT ON app.work_order_clock_extension
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_clock_extension_recorded_stamp();
