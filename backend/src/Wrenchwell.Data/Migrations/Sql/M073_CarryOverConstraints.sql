-- M073 (Run 6 round R4, carry-over constraints: CO-R6-7 items 1, 5 and 6; grounding_C 2.7, 3.6, 3.10; Run 6 Architecture
-- Addendum D24 and section 4; R4 build contract sections 0 and 1). Additive only: M001-M072 are not edited (M059, M060, M063,
-- M067 and M068 are read, never changed). Nothing is deleted and no existing value is rewritten.
-- 1. app.stock_transaction.override_reason (CSE-R5-25, RS): the reason of a negative-stock override, stored on the ledger row
--    (StockLedger writes post.OverrideReason.Trim() here; reason_text keeps the MOVEMENT reason, entry CO-R6-7 spec-accuracy
--    finding). ck_stock_transaction_override_reason: a row with negative_override = true carries a reason of 3 to 500
--    characters (a NULL reason fails: the length is coalesced to 0). Added NOT VALID and NOT validated: historic override rows
--    hold their reason only in the audit event and are left as they are (CO-R6-7-AC2); every new row is checked (23514).
--    Residual risk (stated in the entry): ww_app could still write a bogus reason; the rule-reading trigger is the listed option.
-- 2. app.tg_po_receipt_line_rules (D3, CO-R6-7 item 6): replaced additively with CREATE OR REPLACE (the M063 body, unchanged,
--    plus one rule): expires_on never changes after the insert, whatever the line's state (WW003, labelled
--    ck_po_receipt_line_expires_on; the orchestrator R4 ruling names WW003, the immutable-column code; the API maps WW001 and
--    WW003 alike to 409). The approval path (ApproveHeldAsync: state, decision columns and the one-time ledger_transaction_id
--    set) does not write expires_on and keeps working; an accepted or returned line stays frozen as before (WW001
--    ck_po_receipt_line_final). The trigger tg_a_po_receipt_line_rules itself is not touched.
-- 3. fk_asset_bom_line_part (CSE-R5-49, CO-R6-7 item 5): the guarded VALIDATE of M060 is repeated in the same DO-block form. A
--    database with orphan part ids keeps the key NOT VALID (still enforced for new rows) and the migration does not fail; a NOTICE
--    names the orphan count. reporting.v_bom_line_orphan_parts (security_invoker, ww_app SELECT; RLS limits it to the
--    organization in context) is the read-only orphan list an administrator works from (docs/runbooks/bom-orphans.md); nothing
--    is changed automatically. After the clean-up a later migration (or the runbook's VALIDATE) validates the key.
-- Locks: ADD COLUMN of a nullable column without a default and ADD CONSTRAINT ... NOT VALID are catalog-only (brief ACCESS
-- EXCLUSIVE lock on app.stock_transaction, no scan, no rewrite of the append-only ledger); CREATE OR REPLACE FUNCTION takes no
-- table lock; VALIDATE CONSTRAINT on app.asset_bom_line scans it once under SHARE UPDATE EXCLUSIVE (a small table).

-- ---------------------------------------------------------------- 1. stock_transaction.override_reason (CSE-R5-25)
ALTER TABLE app.stock_transaction ADD COLUMN override_reason text;
-- an override names its reason (3 to 500 characters); new rows only (historic rows are not validated, no data rewritten)
ALTER TABLE app.stock_transaction ADD CONSTRAINT ck_stock_transaction_override_reason CHECK (
  NOT negative_override OR coalesce(char_length(btrim(override_reason)), 0) BETWEEN 3 AND 500) NOT VALID;
-- the override report reads the override rows with their reason (the M059 partial index on negative_override still serves it)

-- ---------------------------------------------------------------- 2. po_receipt_line.expires_on immutable (D3)
-- RL1-RL5 at the database floor (WW001, labelled) exactly as M063, plus D3: expires_on is written at the insert only (WW003).
-- Fires first (name order).
CREATE OR REPLACE FUNCTION app.tg_po_receipt_line_rules() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep_cols text[] := ARRAY['row_version','updated_at','updated_by','ledger_transaction_id'];
BEGIN
  IF TG_OP = 'INSERT' THEN
    IF NEW.kind = 'receive' AND NEW.state NOT IN ('held','accepted') THEN
      RAISE EXCEPTION 'receipt line %: a received line is saved held or accepted', NEW.id
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_po_receipt_line_transition';
    END IF;
    RETURN NEW;
  END IF;
  IF NEW.expires_on IS DISTINCT FROM OLD.expires_on THEN
    RAISE EXCEPTION 'receipt line %: the expiry date is written with the received quantity and never changes', OLD.id
      USING ERRCODE = 'WW003', CONSTRAINT = 'ck_po_receipt_line_expires_on';
  END IF;
  IF OLD.state IN ('accepted','returned') AND (
       (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols)
       OR (OLD.ledger_transaction_id IS NOT NULL AND NEW.ledger_transaction_id IS DISTINCT FROM OLD.ledger_transaction_id)) THEN
    RAISE EXCEPTION 'receipt line % is % and cannot change (a return to vendor is a new line)', OLD.id, OLD.state
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_po_receipt_line_final';
  END IF;
  RETURN NEW;
END $$;

-- ---------------------------------------------------------------- 3. fk_asset_bom_line_part (CSE-R5-49)
-- validated only when every existing value names a part; otherwise the key stays NOT VALID (no data is rewritten)
DO $$
DECLARE orphans bigint;
BEGIN
  IF EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'fk_asset_bom_line_part' AND conrelid = 'app.asset_bom_line'::regclass AND NOT convalidated) THEN
    BEGIN
      ALTER TABLE app.asset_bom_line VALIDATE CONSTRAINT fk_asset_bom_line_part;
    EXCEPTION WHEN foreign_key_violation THEN
      SELECT count(*) INTO orphans FROM app.asset_bom_line b
      WHERE b.part_id IS NOT NULL AND NOT EXISTS (SELECT 1 FROM app.part p WHERE p.org_id = b.org_id AND p.id = b.part_id);
      RAISE NOTICE 'M073: app.asset_bom_line holds % part_id value(s) that name no part; fk_asset_bom_line_part stays NOT VALID (see docs/runbooks/bom-orphans.md)', orphans;
    END;
  END IF;
END $$;

-- the read-only orphan list of the organization in context (an administrator report; nothing is changed automatically)
CREATE VIEW reporting.v_bom_line_orphan_parts WITH (security_invoker = true) AS
SELECT b.org_id, b.id AS bom_line_id, b.asset_id, b.part_id
FROM app.asset_bom_line b
WHERE b.part_id IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM app.part p WHERE p.org_id = b.org_id AND p.id = b.part_id);
REVOKE ALL ON reporting.v_bom_line_orphan_parts FROM PUBLIC;
GRANT SELECT ON reporting.v_bom_line_orphan_parts TO ww_app;
