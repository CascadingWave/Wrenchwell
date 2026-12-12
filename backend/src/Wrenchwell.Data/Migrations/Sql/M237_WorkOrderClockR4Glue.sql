-- M237 (Run 14 round R4, clock glue for the refrigerant repair chain; Functional Spec Refrigerant R4 sections 2.4 (M251), 2.6, 3.2, 3.3,
-- 4.2 and 4.3; REF-36, REF-39, REF-40, REF-46; Addendum RR12, RC14, RC16). The spec's proposed number M251 is taken as M237 (RC16).
-- Additive only: M001-M130 and M200-M236 are not edited. No new table, no data change (existing rows get null or false, which every new
-- CHECK holds).
-- app.work_order_clock gains:
-- 1. variant text NULL CHECK in (industrial_process_shutdown), deadline clocks only (ck_work_order_clock_variant): the shutdown variant of
--    REF-40, changed only by ChangeVariantAsync (person, reason, a correction row kind variant, M240); null = the normal length.
-- 2. late_discovered boolean NOT NULL DEFAULT false: the chain was created from a confirm task (case b) or its start is beyond the admin
--    margin (REF-36, REF-39). Written at insert, never changes (WW003).
-- 3. closed_reason_kind text NULL CHECK in (not_applicable_start_corrected, manual), only on a closed clock
--    (ck_work_order_clock_closed_reason_kind): why a clock was closed; the M046 closed reason text keeps the decision reason. Written once.
-- 4. start_record_review_since timestamptz NULL: the case (c) flag (the start record no longer exceeds, or a date move is blocked by a
--    recorded extension or an open pause); deadline clocks only (ck_work_order_clock_start_record_review); cleared by a keep decision. Set
--    from the database clock by the guard below whatever the client sent.
-- NOT added (spec-accuracy, disclosed): second_input_local_date already exists on app.work_order_clock since M046 (spec 2.4 lists it under
-- M251 as C5 of R3); R4 reads and corrects the M046 column.
-- 5. tg_a_work_order_clock_r4_guard (BEFORE UPDATE, a SEPARATE trigger, the M218 / M225 precedent, so the M085 tg_immutable_keys list is
--    NOT recreated; WW003): late_discovered never changes; closed_reason_kind is written once (null to a value) and never changes after;
--    variant and start_record_review_since never change on a terminal clock (satisfied, closed or transferred: 409 terminal, spec 3.3); a
--    newly set start_record_review_since is stamped with now().
-- 6. ix_work_order_clock_start_record_review (org_id, site_id) WHERE start_record_review_since IS NOT NULL: the flagged clocks list.
-- The R1 provisional columns and their guard (M225) are not touched.
-- Locks: ADD COLUMN with a constant default or nullable (catalog only, no rewrite); each CHECK is added NOT VALID and validated after (a scan
-- without rewrite under SHARE UPDATE EXCLUSIVE); CREATE TRIGGER takes a short SHARE ROW EXCLUSIVE lock; the partial index is built with a
-- plain CREATE INDEX (a SHARE lock on app.work_order_clock for the scan, writes wait; every existing row is outside the predicate, so the
-- index is empty and the scan is the only cost). Flagged for Gate 3 as the one scan of a growing table.

-- ---------------------------------------------------------------- 1 to 4. columns and CHECKs
ALTER TABLE app.work_order_clock ADD COLUMN variant text;
ALTER TABLE app.work_order_clock ADD CONSTRAINT ck_work_order_clock_variant CHECK (
  variant IS NULL OR (variant IN ('industrial_process_shutdown') AND rule_type = 'deadline')) NOT VALID;
ALTER TABLE app.work_order_clock VALIDATE CONSTRAINT ck_work_order_clock_variant;
ALTER TABLE app.work_order_clock ADD COLUMN late_discovered boolean DEFAULT false NOT NULL;
ALTER TABLE app.work_order_clock ADD COLUMN closed_reason_kind text;
ALTER TABLE app.work_order_clock ADD CONSTRAINT ck_work_order_clock_closed_reason_kind CHECK (
  closed_reason_kind IS NULL OR (closed_reason_kind IN ('not_applicable_start_corrected','manual') AND deadline_status = 'closed')) NOT VALID;
ALTER TABLE app.work_order_clock VALIDATE CONSTRAINT ck_work_order_clock_closed_reason_kind;
ALTER TABLE app.work_order_clock ADD COLUMN start_record_review_since timestamptz;
ALTER TABLE app.work_order_clock ADD CONSTRAINT ck_work_order_clock_start_record_review CHECK (
  start_record_review_since IS NULL OR rule_type = 'deadline') NOT VALID;
ALTER TABLE app.work_order_clock VALIDATE CONSTRAINT ck_work_order_clock_start_record_review;

-- ---------------------------------------------------------------- 5. guard (WW003)
CREATE FUNCTION app.tg_work_order_clock_r4_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.late_discovered IS DISTINCT FROM OLD.late_discovered THEN
    RAISE EXCEPTION 'the late_discovered flag of clock % never changes', OLD.id USING ERRCODE = 'WW003', CONSTRAINT = 'ck_work_order_clock_r4_guard';
  END IF;
  IF OLD.closed_reason_kind IS NOT NULL AND NEW.closed_reason_kind IS DISTINCT FROM OLD.closed_reason_kind THEN
    RAISE EXCEPTION 'the closed reason kind of clock % is written once', OLD.id USING ERRCODE = 'WW003', CONSTRAINT = 'ck_work_order_clock_r4_guard';
  END IF;
  IF OLD.deadline_status IN ('satisfied','closed','transferred')
     AND (NEW.variant IS DISTINCT FROM OLD.variant OR NEW.start_record_review_since IS DISTINCT FROM OLD.start_record_review_since) THEN
    RAISE EXCEPTION 'clock % is % and its variant and review flag cannot change', OLD.id, OLD.deadline_status
      USING ERRCODE = 'WW003', CONSTRAINT = 'ck_work_order_clock_r4_guard';
  END IF;
  IF OLD.start_record_review_since IS NULL AND NEW.start_record_review_since IS NOT NULL THEN
    NEW.start_record_review_since := now();
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_work_order_clock_r4_guard BEFORE UPDATE ON app.work_order_clock FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_clock_r4_guard();

-- ---------------------------------------------------------------- 6. the flagged clocks list
CREATE INDEX ix_work_order_clock_start_record_review ON app.work_order_clock (org_id, site_id) WHERE start_record_review_since IS NOT NULL;
