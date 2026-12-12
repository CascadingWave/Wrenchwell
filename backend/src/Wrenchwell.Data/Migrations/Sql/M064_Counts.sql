-- M064 (Run 5 round R4, cycle counts: INV-28; Functional Spec Inventory v1 section 11; Run 5 Architecture Addendum D19, A2; R4
-- build contract sections 0 (K230 to K232) and 1). Additive only; M001-M063 are not edited. Nothing is deleted and no existing
-- value is rewritten.
-- Every NEW table: composite primary key (org_id, id), UUIDv7 id, every foreign key carries org_id, RLS ENABLE + FORCE with
-- ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE grant (tg_reject_delete, WW002), tg_reject_truncate, the common
-- audit columns, row_version with tg_bump_row_version, tg_immutable_keys, an index on every foreign key. Quantities are exact
-- decimals numeric(18,4), values numeric(14,2).
-- 1. app.count_sheet (D19): number (numbering kind count_sheet, "CNT-", since M059) unique per organization; storeroom and its
--    site (keyed against the storeroom's site); tier A | B | C | adhoc; period_key (for example "A:2026-11") only on a tier
--    sheet and unique per organization, storeroom and tier (uq_count_sheet_period: the plan job's idempotency key; a manual
--    tier sheet may leave it null); a tier sheet is always blind, an ad hoc sheet may be open (ck_count_sheet_blind).
--    state planned | in_progress | submitted | approved | rejected | posted | cancelled, the who-and-when of each step
--    together, the reasons of a rejection and a cancel, and the facts each state needs (ck_count_sheet_state).
--    planned_by carries no user key (the plan job names the system actor; planned_actor_kind human | system).
--    tg_a_count_sheet_rules (WW001, the state table CN1 to CN8 exactly): inserted planned (CN1); planned > in_progress (CN2)
--    | cancelled; in_progress > submitted (CN3) | cancelled; submitted > approved (CN4) | rejected (CN5) | cancelled;
--    rejected > in_progress (CN6, recount) | cancelled; approved > posted (CN7) (ck_count_sheet_transition); posted and
--    cancelled are final (ck_count_sheet_final); the person who approves or rejects counted no line on the sheet
--    (ck_count_sheet_approver, K231). Number, storeroom, site, tier, period_key, blind and planned_by immutable. The
--    over-threshold recount and its waiver are the service's (rule data); waive_note records the waiver.
-- 2. app.count_line: one line per sheet, part, bin and round (uq_count_line_round); round >= 1 (1 the first count, 2 the
--    recount; a recount line names the line it recounts, ck_count_line_recount); snapshot_quantity at start (never returned to
--    a counter while the sheet is blind); counted quantity >= 0 with who and when together (ck_count_line_counted);
--    expected and variance quantities, variance value, over_threshold; adjust_transaction_id the posted ledger row (one line
--    per ledger row, ux_count_line_adjust). tg_a_count_line_rules (WW001): a line is added only while its sheet is planned,
--    in progress or rejected (ck_count_line_insert); a count is entered or changed only while the sheet is in progress
--    (ck_count_line_counting); nothing changes on a line of a cancelled sheet, and on a posted sheet only the posting columns
--    of a line not yet posted (ck_count_line_final); a posted line (adjust row set) never changes (ck_count_line_posted).
--    Sheet, part, bin, round, snapshot and recounted line immutable (WW003).
-- Locks: two new, empty tables.

-- ---------------------------------------------------------------- 1. count_sheet (D19)
CREATE TABLE app.count_sheet (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  number text CHECK (char_length(number) BETWEEN 1 AND 30) NOT NULL,
  storeroom_id uuid NOT NULL,
  site_id uuid NOT NULL,
  tier text CHECK (tier IN ('A','B','C','adhoc')) NOT NULL,
  period_key text CHECK (period_key IS NULL OR char_length(btrim(period_key)) BETWEEN 1 AND 20),
  scheduled_date date NOT NULL,
  blind boolean DEFAULT true NOT NULL,
  state text DEFAULT 'planned' CHECK (state IN ('planned','in_progress','submitted','approved','rejected','posted','cancelled')) NOT NULL,
  planned_by uuid NOT NULL,
  planned_actor_kind text DEFAULT 'human' CHECK (planned_actor_kind IN ('human','system')) NOT NULL,
  started_at timestamptz,
  started_by uuid,
  submitted_at timestamptz,
  submitted_by uuid,
  approved_at timestamptz,
  approved_by uuid,
  waive_note text CHECK (waive_note IS NULL OR char_length(btrim(waive_note)) BETWEEN 1 AND 500),
  rejected_at timestamptz,
  rejected_by uuid,
  rejected_reason text CHECK (rejected_reason IS NULL OR char_length(btrim(rejected_reason)) BETWEEN 1 AND 500),
  posted_at timestamptz,
  posted_by uuid,
  cancelled_at timestamptz,
  cancelled_by uuid,
  cancelled_reason text CHECK (cancelled_reason IS NULL OR char_length(btrim(cancelled_reason)) BETWEEN 1 AND 500),
  note text CHECK (note IS NULL OR char_length(btrim(note)) BETWEEN 1 AND 500),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.count_sheet ADD CONSTRAINT pk_count_sheet PRIMARY KEY (org_id, id);
ALTER TABLE app.count_sheet ADD CONSTRAINT uq_count_sheet_number UNIQUE (org_id, number);
-- one sheet per storeroom, tier and period (the plan job's idempotency key; 23505 -> count_exists)
ALTER TABLE app.count_sheet ADD CONSTRAINT uq_count_sheet_period UNIQUE (org_id, storeroom_id, tier, period_key);
-- a period belongs to a tier sheet; a tier sheet is always blind
ALTER TABLE app.count_sheet ADD CONSTRAINT ck_count_sheet_period CHECK (period_key IS NULL OR tier <> 'adhoc');
ALTER TABLE app.count_sheet ADD CONSTRAINT ck_count_sheet_blind CHECK (blind OR tier = 'adhoc');
-- the who and when of each step together; a reason belongs to its step
ALTER TABLE app.count_sheet ADD CONSTRAINT ck_count_sheet_steps CHECK (
  (started_at IS NULL) = (started_by IS NULL)
  AND (submitted_at IS NULL) = (submitted_by IS NULL)
  AND (approved_at IS NULL) = (approved_by IS NULL)
  AND (rejected_at IS NULL) = (rejected_by IS NULL)
  AND (rejected_at IS NULL) = (rejected_reason IS NULL)
  AND (posted_at IS NULL) = (posted_by IS NULL)
  AND (cancelled_at IS NULL) = (cancelled_by IS NULL)
  AND (cancelled_at IS NULL) = (cancelled_reason IS NULL)
  AND (waive_note IS NULL OR approved_at IS NOT NULL));
-- the facts each state needs (the state table CN1 to CN8)
ALTER TABLE app.count_sheet ADD CONSTRAINT ck_count_sheet_state CHECK (
  (state = 'cancelled') = (cancelled_at IS NOT NULL)
  AND (state <> 'planned' OR (started_at IS NULL AND submitted_at IS NULL AND approved_at IS NULL AND rejected_at IS NULL AND posted_at IS NULL))
  AND (state <> 'in_progress' OR (started_at IS NOT NULL AND approved_at IS NULL AND posted_at IS NULL))
  AND (state <> 'submitted' OR (started_at IS NOT NULL AND submitted_at IS NOT NULL AND approved_at IS NULL AND posted_at IS NULL))
  AND (state <> 'approved' OR (submitted_at IS NOT NULL AND approved_at IS NOT NULL AND posted_at IS NULL))
  AND (state <> 'rejected' OR (submitted_at IS NOT NULL AND rejected_at IS NOT NULL AND approved_at IS NULL AND posted_at IS NULL))
  AND (state <> 'posted' OR (approved_at IS NOT NULL AND posted_at IS NOT NULL))
  AND (state <> 'cancelled' OR (approved_at IS NULL AND posted_at IS NULL)));
ALTER TABLE app.count_sheet ADD CONSTRAINT fk_count_sheet_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.count_sheet ADD CONSTRAINT fk_count_sheet_storeroom_id FOREIGN KEY (org_id, storeroom_id) REFERENCES app.stock_location (org_id, id);
-- the site is the snapshot of the storeroom's site
ALTER TABLE app.count_sheet ADD CONSTRAINT fk_count_sheet_site_id FOREIGN KEY (org_id, site_id, storeroom_id) REFERENCES app.stock_location (org_id, site_id, id);
ALTER TABLE app.count_sheet ADD CONSTRAINT fk_count_sheet_started_by FOREIGN KEY (org_id, started_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.count_sheet ADD CONSTRAINT fk_count_sheet_submitted_by FOREIGN KEY (org_id, submitted_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.count_sheet ADD CONSTRAINT fk_count_sheet_approved_by FOREIGN KEY (org_id, approved_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.count_sheet ADD CONSTRAINT fk_count_sheet_rejected_by FOREIGN KEY (org_id, rejected_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.count_sheet ADD CONSTRAINT fk_count_sheet_posted_by FOREIGN KEY (org_id, posted_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.count_sheet ADD CONSTRAINT fk_count_sheet_cancelled_by FOREIGN KEY (org_id, cancelled_by) REFERENCES app.app_user (org_id, id);
-- the list (storeroom or site, state filters, schedule order)
CREATE INDEX ix_count_sheet_storeroom_id ON app.count_sheet (org_id, storeroom_id, state, scheduled_date);
CREATE INDEX ix_count_sheet_site_id ON app.count_sheet (org_id, site_id, state, scheduled_date);
CREATE INDEX ix_count_sheet_started_by ON app.count_sheet (org_id, started_by) WHERE started_by IS NOT NULL;
CREATE INDEX ix_count_sheet_submitted_by ON app.count_sheet (org_id, submitted_by) WHERE submitted_by IS NOT NULL;
CREATE INDEX ix_count_sheet_approved_by ON app.count_sheet (org_id, approved_by) WHERE approved_by IS NOT NULL;
CREATE INDEX ix_count_sheet_rejected_by ON app.count_sheet (org_id, rejected_by) WHERE rejected_by IS NOT NULL;
CREATE INDEX ix_count_sheet_posted_by ON app.count_sheet (org_id, posted_by) WHERE posted_by IS NOT NULL;
CREATE INDEX ix_count_sheet_cancelled_by ON app.count_sheet (org_id, cancelled_by) WHERE cancelled_by IS NOT NULL;
ALTER TABLE app.count_sheet ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.count_sheet FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.count_sheet AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.count_sheet FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.count_sheet TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.count_sheet FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.count_sheet FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.count_sheet FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.count_sheet FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'number', 'storeroom_id', 'site_id', 'tier', 'period_key', 'blind', 'planned_by', 'planned_actor_kind', 'created_at', 'created_by');

-- the state table CN1 to CN8 at the database floor (WW001, labelled; the service checks first and answers 409
-- count_invalid_transition). Fires first (name order).
CREATE FUNCTION app.tg_count_sheet_rules() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep_cols text[] := ARRAY['row_version','updated_at','updated_by'];
BEGIN
  IF TG_OP = 'INSERT' THEN
    IF NEW.state <> 'planned' THEN
      RAISE EXCEPTION 'count sheet %: a new sheet is saved planned', NEW.number
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_count_sheet_transition';
    END IF;
    RETURN NEW;
  END IF;
  IF OLD.state IN ('posted','cancelled') THEN
    IF (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
      RAISE EXCEPTION 'count sheet % is % and cannot change', OLD.number, OLD.state
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_count_sheet_final';
    END IF;
    RETURN NEW;
  END IF;
  IF NEW.state IS DISTINCT FROM OLD.state AND (OLD.state || '>' || NEW.state) NOT IN (
       'planned>in_progress', 'planned>cancelled',
       'in_progress>submitted', 'in_progress>cancelled',
       'submitted>approved', 'submitted>rejected', 'submitted>cancelled',
       'rejected>in_progress', 'rejected>cancelled',
       'approved>posted') THEN
    RAISE EXCEPTION 'count sheet %: % cannot become %', OLD.number, OLD.state, NEW.state
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_count_sheet_transition';
  END IF;
  -- CN4 / CN5: the person who approves or rejects counted no line on the sheet (409 approver_is_counter)
  IF OLD.state = 'submitted' AND NEW.state IN ('approved','rejected') AND EXISTS (
       SELECT 1 FROM app.count_line l
       WHERE l.org_id = NEW.org_id AND l.sheet_id = NEW.id
         AND l.counted_by = CASE WHEN NEW.state = 'approved' THEN NEW.approved_by ELSE NEW.rejected_by END) THEN
    RAISE EXCEPTION 'count sheet %: a person who counted on the sheet does not decide it', OLD.number
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_count_sheet_approver';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_count_sheet_rules BEFORE INSERT OR UPDATE ON app.count_sheet
  FOR EACH ROW EXECUTE FUNCTION app.tg_count_sheet_rules();

-- ---------------------------------------------------------------- 2. count_line
CREATE TABLE app.count_line (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  sheet_id uuid NOT NULL,
  part_id uuid NOT NULL,
  bin_id uuid NOT NULL,
  round smallint DEFAULT 1 CHECK (round >= 1) NOT NULL,
  recounts_line_id uuid,
  snapshot_quantity numeric(18,4) NOT NULL,
  counted_quantity numeric(18,4) CHECK (counted_quantity IS NULL OR counted_quantity >= 0),
  counted_by uuid,
  counted_at timestamptz,
  recount_requested boolean DEFAULT false NOT NULL,
  expected_quantity numeric(18,4),
  variance_quantity numeric(18,4),
  variance_value_usd numeric(14,2),
  over_threshold boolean DEFAULT false NOT NULL,
  adjust_transaction_id uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.count_line ADD CONSTRAINT pk_count_line PRIMARY KEY (org_id, id);
ALTER TABLE app.count_line ADD CONSTRAINT uq_count_line_round UNIQUE (org_id, sheet_id, part_id, bin_id, round);
-- a count names who and when, together (0 is a count; blank is not)
ALTER TABLE app.count_line ADD CONSTRAINT ck_count_line_counted CHECK (
  (counted_quantity IS NULL) = (counted_by IS NULL) AND (counted_quantity IS NULL) = (counted_at IS NULL));
-- a recount line (round 2 onwards) names the line it recounts; a first count does not
ALTER TABLE app.count_line ADD CONSTRAINT ck_count_line_recount CHECK (
  (round = 1) = (recounts_line_id IS NULL) AND (recounts_line_id IS NULL OR recounts_line_id <> id));
-- the variance is counted minus expected, once both are known; a posted line has its variance
ALTER TABLE app.count_line ADD CONSTRAINT ck_count_line_variance CHECK (
  (variance_quantity IS NULL OR (expected_quantity IS NOT NULL AND counted_quantity IS NOT NULL AND variance_quantity = counted_quantity - expected_quantity))
  AND (variance_value_usd IS NULL OR variance_quantity IS NOT NULL)
  AND (adjust_transaction_id IS NULL OR (variance_quantity IS NOT NULL AND variance_quantity <> 0)));
ALTER TABLE app.count_line ADD CONSTRAINT fk_count_line_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.count_line ADD CONSTRAINT fk_count_line_sheet_id FOREIGN KEY (org_id, sheet_id) REFERENCES app.count_sheet (org_id, id);
ALTER TABLE app.count_line ADD CONSTRAINT fk_count_line_part_id FOREIGN KEY (org_id, part_id) REFERENCES app.part (org_id, id);
ALTER TABLE app.count_line ADD CONSTRAINT fk_count_line_bin_id FOREIGN KEY (org_id, bin_id) REFERENCES app.stock_location (org_id, id);
ALTER TABLE app.count_line ADD CONSTRAINT fk_count_line_recounts_line_id FOREIGN KEY (org_id, recounts_line_id) REFERENCES app.count_line (org_id, id);
ALTER TABLE app.count_line ADD CONSTRAINT fk_count_line_counted_by FOREIGN KEY (org_id, counted_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.count_line ADD CONSTRAINT fk_count_line_adjust_transaction_id FOREIGN KEY (org_id, adjust_transaction_id) REFERENCES app.stock_transaction (org_id, id);
-- one line per ledger row (the idempotent post)
CREATE UNIQUE INDEX ux_count_line_adjust ON app.count_line (org_id, adjust_transaction_id) WHERE adjust_transaction_id IS NOT NULL;
CREATE INDEX ix_count_line_sheet_id ON app.count_line (org_id, sheet_id, round);
CREATE INDEX ix_count_line_part_id ON app.count_line (org_id, part_id);
CREATE INDEX ix_count_line_bin_id ON app.count_line (org_id, bin_id);
CREATE INDEX ix_count_line_recounts_line_id ON app.count_line (org_id, recounts_line_id) WHERE recounts_line_id IS NOT NULL;
-- "who counted on this sheet" (the approver-is-counter check)
CREATE INDEX ix_count_line_counted_by ON app.count_line (org_id, counted_by, sheet_id) WHERE counted_by IS NOT NULL;
ALTER TABLE app.count_line ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.count_line FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.count_line AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.count_line FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.count_line TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.count_line FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.count_line FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.count_line FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.count_line FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'sheet_id', 'part_id', 'bin_id', 'round', 'recounts_line_id', 'snapshot_quantity', 'created_at', 'created_by');

-- the line side of the state table (WW001, labelled). The sheet row is read FOR SHARE so a transition committing at the same
-- moment is serialized with the line write. Fires first (name order).
CREATE FUNCTION app.tg_count_line_rules() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  keep_cols text[] := ARRAY['row_version','updated_at','updated_by'];
  post_cols text[] := ARRAY['row_version','updated_at','updated_by','expected_quantity','variance_quantity','variance_value_usd','over_threshold','adjust_transaction_id'];
  s_state text;
BEGIN
  SELECT s.state INTO s_state FROM app.count_sheet s WHERE s.org_id = NEW.org_id AND s.id = NEW.sheet_id FOR SHARE;
  -- a missing sheet is the key's error (23503)
  IF NOT FOUND THEN
    RETURN NEW;
  END IF;
  IF TG_OP = 'INSERT' THEN
    IF s_state NOT IN ('planned','in_progress','rejected') THEN
      RAISE EXCEPTION 'count line %: lines are added while the sheet is planned, in progress or rejected (recount)', NEW.id
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_count_line_insert';
    END IF;
    RETURN NEW;
  END IF;
  IF OLD.adjust_transaction_id IS NOT NULL AND (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
    RAISE EXCEPTION 'count line % is posted and cannot change', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_count_line_posted';
  END IF;
  IF s_state = 'cancelled' AND (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
    RAISE EXCEPTION 'count line %: the sheet is cancelled', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_count_line_final';
  END IF;
  IF s_state = 'posted' AND (to_jsonb(NEW) - post_cols) IS DISTINCT FROM (to_jsonb(OLD) - post_cols) THEN
    RAISE EXCEPTION 'count line %: the sheet is posted', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_count_line_final';
  END IF;
  IF (NEW.counted_quantity, NEW.counted_by, NEW.counted_at) IS DISTINCT FROM (OLD.counted_quantity, OLD.counted_by, OLD.counted_at)
     AND s_state <> 'in_progress' THEN
    RAISE EXCEPTION 'count line %: a count is entered while the sheet is in progress', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_count_line_counting';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_count_line_rules BEFORE INSERT OR UPDATE ON app.count_line
  FOR EACH ROW EXECUTE FUNCTION app.tg_count_line_rules();
