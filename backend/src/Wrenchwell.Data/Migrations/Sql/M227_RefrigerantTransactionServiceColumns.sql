-- M227 (Run 14 round R2, Pack C refrigerant service columns; Functional Spec Refrigerant R2 sections 2.2, 3.1, 3.2; REF-11, REF-12, REF-14,
-- REF-19; Addendum RR5, RC10, RC16; rulings F1317, F1322, F1324). The spec's proposed number M232 is taken as M227 (RC16: the next free
-- number). Additive only: M001-M130 and M200-M226 are not edited. app.refrigerant_transaction was created in this run by M226 and stays
-- append-only (no UPDATE grant, the M226 frozen trigger); this migration only adds nullable columns, CHECKs, one BEFORE INSERT trigger and an
-- index.
-- Columns (each ADD COLUMN IF NOT EXISTS):
--   reason_code: the REQUESTED reason (closed vocabulary; the codes are structure because the arithmetic keys on them; which codes are exempt
--     is parameter-set data). Additions (direction add): leak_service, new_installation, post_retrofit, seasonal_variance, other. Removals
--     (direction recover): seasonal_removal, leak_service_removal, retrofit_removal, other_removal, or none. A disposal_removal row and a
--     reversal row have none. The code the calculation used (the effective code) is a calculation input, never stored here.
--   reason_text: 3 to 500 characters when set; required for an addition whose code is not leak_service; on a reversal row it is the
--     reversal reason, 10 to 500 characters.
--   service_event_ref: groups additions of one leak service event (REF-19), 1 to 80 characters; never on a reversal row.
--   cylinder_id: the source or destination cylinder (plain uuid here; its FK fk_refrigerant_transaction_cylinder_id and index come in M231
--     because app.refrigerant_cylinder is created in M229).
--   contractor_company: 1 to 200 characters, required when source = 'contractor'.
-- NOT added (rulings): no performer or technician column (RC10, F1317: the M226 stamp columns performer_user_id and performer_name hold the
-- person; for a contractor row performer_name is the technician, F1322), no calc_run_id (F1322; the run names the row through its input
-- transaction_id and the series appliance:<asset id>), no documentation column (the documentation is app.refrigerant_transaction_addendum,
-- M228, because the row is never updated).
-- The reason CHECK is added NOT VALID: rows posted by the R1 build before the vocabulary existed (local and test databases only) keep a null
-- reason; every new row is checked. The other CHECKs hold for every existing row (all new columns are null) and are validated.
-- tg_refrigerant_transaction_r2_check (BEFORE INSERT, 23514 ck_refrigerant_transaction_reversal_cylinder): a reversal repeats the cylinder
-- of the row it reverses, so the cylinder sums cancel by construction. A row of another organization than the context is left to the policy
-- (42501, the K520 pattern of M212/M226); a missing original is left to the FK (23503).
-- Locks: ALTER TABLE on one table created in this run (a few rows at most); the index is built on that small table.

ALTER TABLE app.refrigerant_transaction ADD COLUMN IF NOT EXISTS reason_code text;
ALTER TABLE app.refrigerant_transaction ADD COLUMN IF NOT EXISTS reason_text text;
ALTER TABLE app.refrigerant_transaction ADD COLUMN IF NOT EXISTS service_event_ref text;
ALTER TABLE app.refrigerant_transaction ADD COLUMN IF NOT EXISTS cylinder_id uuid;
ALTER TABLE app.refrigerant_transaction ADD COLUMN IF NOT EXISTS contractor_company text;

-- the closed vocabulary (any row, any direction) and the length bounds of the free text
ALTER TABLE app.refrigerant_transaction ADD CONSTRAINT ck_refrigerant_transaction_reason_code CHECK (
  reason_code IS NULL OR reason_code IN ('leak_service','new_installation','post_retrofit','seasonal_variance','other',
                                         'seasonal_removal','leak_service_removal','retrofit_removal','other_removal'));
ALTER TABLE app.refrigerant_transaction ADD CONSTRAINT ck_refrigerant_transaction_reason_text CHECK (
  reason_text IS NULL OR char_length(btrim(reason_text)) BETWEEN 3 AND 500 AND char_length(reason_text) <= 500);
ALTER TABLE app.refrigerant_transaction ADD CONSTRAINT ck_refrigerant_transaction_service_event_ref CHECK (
  service_event_ref IS NULL OR char_length(btrim(service_event_ref)) BETWEEN 1 AND 80 AND char_length(service_event_ref) <= 80);
ALTER TABLE app.refrigerant_transaction ADD CONSTRAINT ck_refrigerant_transaction_contractor_company CHECK (
  contractor_company IS NULL OR char_length(btrim(contractor_company)) BETWEEN 1 AND 200 AND char_length(contractor_company) <= 200);
-- REF-11: a contractor row names the company and the technician (performer_name, F1322)
ALTER TABLE app.refrigerant_transaction ADD CONSTRAINT ck_refrigerant_transaction_contractor CHECK (
  source <> 'contractor' OR (contractor_company IS NOT NULL AND performer_name IS NOT NULL));
-- a grouping reference never sits on a reversal row
ALTER TABLE app.refrigerant_transaction ADD CONSTRAINT ck_refrigerant_transaction_service_event_reversal CHECK (
  reverses_id IS NULL OR service_event_ref IS NULL);
-- REF-12, REF-14: a reversal has no code and a reason of 10 to 500; an addition has an addition code and, unless leak_service, a reason; a
-- recovery has a removal code or none; a disposal removal has none (NOT VALID: see the header)
ALTER TABLE app.refrigerant_transaction ADD CONSTRAINT ck_refrigerant_transaction_reason CHECK (
  CASE
    WHEN reverses_id IS NOT NULL THEN
      reason_code IS NULL AND reason_text IS NOT NULL AND char_length(btrim(reason_text)) BETWEEN 10 AND 500
    WHEN direction = 'add' THEN
      reason_code IS NOT NULL AND reason_code IN ('leak_service','new_installation','post_retrofit','seasonal_variance','other')
      AND (reason_code = 'leak_service' OR (reason_text IS NOT NULL AND char_length(btrim(reason_text)) BETWEEN 3 AND 500))
    WHEN direction = 'recover' THEN
      reason_code IS NULL OR reason_code IN ('seasonal_removal','leak_service_removal','retrofit_removal','other_removal')
    ELSE reason_code IS NULL
  END) NOT VALID;

-- the daily contractor-documentation reminder job (REF-11) reads contractor rows per site by age
CREATE INDEX ix_refrigerant_transaction_contractor_open ON app.refrigerant_transaction (org_id, site_id, created_at) WHERE source = 'contractor';

-- a reversal repeats the cylinder of the row it reverses (23514); a missing original is left to the FK (23503)
CREATE FUNCTION app.tg_refrigerant_transaction_r2_check() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE c uuid;
BEGIN
  IF NEW.org_id IS DISTINCT FROM NULLIF(current_setting('app.org_id', true), '')::uuid THEN
    RETURN NEW;
  END IF;
  IF NEW.reverses_id IS NULL THEN
    RETURN NEW;
  END IF;
  SELECT t.cylinder_id INTO c FROM app.refrigerant_transaction t WHERE t.org_id = NEW.org_id AND t.id = NEW.reverses_id;
  IF NOT FOUND THEN
    RETURN NEW;
  END IF;
  IF c IS DISTINCT FROM NEW.cylinder_id THEN
    RAISE EXCEPTION 'refrigerant transaction %: a reversal names the cylinder of the row it reverses (%)', NEW.id, NEW.reverses_id
      USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_refrigerant_transaction_reversal_cylinder';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_refrigerant_transaction_r2_check BEFORE INSERT ON app.refrigerant_transaction FOR EACH ROW EXECUTE FUNCTION app.tg_refrigerant_transaction_r2_check();
