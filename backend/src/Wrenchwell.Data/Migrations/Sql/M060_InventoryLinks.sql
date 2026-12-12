-- M060 (Run 5 round R1, inventory links to existing tables: INV-06, INV-15 (columns only; logic R2), INV-30 (asset flag),
-- WOM-21; Run 5 Architecture Addendum D7, D12, D18, D20; R1 build contract section 1). Additive only; M001-M059 are not
-- edited (the two work_order_part_line CHECKs are dropped and re-added under the same name with every earlier value kept,
-- NOT VALID then validated; tg_immutable_keys of work_order_part_line is NOT re-created: the M049 list stands and the new
-- columns are mutable). Nothing is deleted and no existing value is rewritten.
-- 1. app.work_order_part_line (REUSE, D12): part_id (catalogue part), bin_id (the bin issued from), reservation_id,
--    issue_transaction_id (the ledger row of the issue), substituted_for_part_id (an alternate issued in place of the
--    planned part), issued_quantity and returned_quantity (base unit, >= 0, returned not above issued,
--    ck_work_order_part_line_issued). Keys to part, stock_location, stock_reservation and stock_transaction (same
--    organization), NOT VALID then validated (the columns are null on every existing row). state gains reserved, issued,
--    returned (planned | reserved | issued | returned | used | not_used); source gains direct (entered | pm | direct; a
--    direct purchase line, D17). Existing text lines stay valid as non-catalogue lines.
-- 2. app.pm_part_line.part_id (D18): the catalogue part of a PM part line (the text stays valid), key to part.
-- 3. app.asset_bom_line.part_id (D7): the M008 column becomes a real composite key to part. Added NOT VALID; validated in
--    a guarded block: if an existing non-null part_id names no part, the key stays NOT VALID (new and changed rows are still
--    checked) and a NOTICE says so; nothing is nulled or rewritten. (BomService has never written part_id, so every
--    existing value is expected to be null.)
-- 4. app.asset.measuring_instrument (D20, INV-30): boolean, default false.
-- Not here, by design: label_format has no target-kind column (part and bin labels need no schema change; no print record,
-- F9); import target kinds wait for M065 (INV-33, R4).
-- Locks: work_order_part_line, asset_bom_line, pm_part_line and asset: nullable columns or columns with a constant default
-- (catalog only, no rewrite); CHECKs and keys added NOT VALID and validated (SHARE UPDATE EXCLUSIVE during one scan each,
-- writes continue; flagged: work_order_part_line holds the part lines of Run 3 and Run 4 orders); the partial indexes on the
-- new columns index no rows but each CREATE INDEX scans its table once under a SHARE lock that blocks writes for the scan
-- (flagged: work_order_part_line and asset_bom_line are small in every known environment).

-- ---------------------------------------------------------------- 1. work_order_part_line
ALTER TABLE app.work_order_part_line ADD COLUMN part_id uuid;
ALTER TABLE app.work_order_part_line ADD COLUMN bin_id uuid;
ALTER TABLE app.work_order_part_line ADD COLUMN reservation_id uuid;
ALTER TABLE app.work_order_part_line ADD COLUMN issue_transaction_id uuid;
ALTER TABLE app.work_order_part_line ADD COLUMN substituted_for_part_id uuid;
ALTER TABLE app.work_order_part_line ADD COLUMN issued_quantity numeric(18,4) DEFAULT 0 NOT NULL;
ALTER TABLE app.work_order_part_line ADD COLUMN returned_quantity numeric(18,4) DEFAULT 0 NOT NULL;
-- issued and returned are base-unit quantities; a line never returns more than it issued
ALTER TABLE app.work_order_part_line ADD CONSTRAINT ck_work_order_part_line_issued CHECK (
  issued_quantity >= 0 AND returned_quantity >= 0 AND returned_quantity <= issued_quantity) NOT VALID;
ALTER TABLE app.work_order_part_line VALIDATE CONSTRAINT ck_work_order_part_line_issued;
ALTER TABLE app.work_order_part_line DROP CONSTRAINT work_order_part_line_state_check;
ALTER TABLE app.work_order_part_line ADD CONSTRAINT work_order_part_line_state_check CHECK (
  state IN ('planned','reserved','issued','returned','used','not_used')) NOT VALID;
ALTER TABLE app.work_order_part_line VALIDATE CONSTRAINT work_order_part_line_state_check;
ALTER TABLE app.work_order_part_line DROP CONSTRAINT work_order_part_line_source_check;
ALTER TABLE app.work_order_part_line ADD CONSTRAINT work_order_part_line_source_check CHECK (source IN ('entered','pm','direct')) NOT VALID;
ALTER TABLE app.work_order_part_line VALIDATE CONSTRAINT work_order_part_line_source_check;
ALTER TABLE app.work_order_part_line ADD CONSTRAINT fk_work_order_part_line_part_id FOREIGN KEY (org_id, part_id) REFERENCES app.part (org_id, id) NOT VALID;
ALTER TABLE app.work_order_part_line VALIDATE CONSTRAINT fk_work_order_part_line_part_id;
ALTER TABLE app.work_order_part_line ADD CONSTRAINT fk_work_order_part_line_bin_id FOREIGN KEY (org_id, bin_id) REFERENCES app.stock_location (org_id, id) NOT VALID;
ALTER TABLE app.work_order_part_line VALIDATE CONSTRAINT fk_work_order_part_line_bin_id;
ALTER TABLE app.work_order_part_line ADD CONSTRAINT fk_work_order_part_line_reservation_id FOREIGN KEY (org_id, reservation_id) REFERENCES app.stock_reservation (org_id, id) NOT VALID;
ALTER TABLE app.work_order_part_line VALIDATE CONSTRAINT fk_work_order_part_line_reservation_id;
ALTER TABLE app.work_order_part_line ADD CONSTRAINT fk_work_order_part_line_issue_transaction_id FOREIGN KEY (org_id, issue_transaction_id) REFERENCES app.stock_transaction (org_id, id) NOT VALID;
ALTER TABLE app.work_order_part_line VALIDATE CONSTRAINT fk_work_order_part_line_issue_transaction_id;
ALTER TABLE app.work_order_part_line ADD CONSTRAINT fk_work_order_part_line_substituted_for_part_id FOREIGN KEY (org_id, substituted_for_part_id) REFERENCES app.part (org_id, id) NOT VALID;
ALTER TABLE app.work_order_part_line VALIDATE CONSTRAINT fk_work_order_part_line_substituted_for_part_id;
CREATE INDEX ix_work_order_part_line_part_id ON app.work_order_part_line (org_id, part_id) WHERE part_id IS NOT NULL;
CREATE INDEX ix_work_order_part_line_bin_id ON app.work_order_part_line (org_id, bin_id) WHERE bin_id IS NOT NULL;
CREATE INDEX ix_work_order_part_line_reservation_id ON app.work_order_part_line (org_id, reservation_id) WHERE reservation_id IS NOT NULL;
CREATE INDEX ix_work_order_part_line_issue_transaction_id ON app.work_order_part_line (org_id, issue_transaction_id) WHERE issue_transaction_id IS NOT NULL;
CREATE INDEX ix_work_order_part_line_substituted_for_part_id ON app.work_order_part_line (org_id, substituted_for_part_id) WHERE substituted_for_part_id IS NOT NULL;

-- ---------------------------------------------------------------- 2. pm_part_line.part_id
ALTER TABLE app.pm_part_line ADD COLUMN part_id uuid;
ALTER TABLE app.pm_part_line ADD CONSTRAINT fk_pm_part_line_part_id FOREIGN KEY (org_id, part_id) REFERENCES app.part (org_id, id) NOT VALID;
ALTER TABLE app.pm_part_line VALIDATE CONSTRAINT fk_pm_part_line_part_id;
CREATE INDEX ix_pm_part_line_part_id ON app.pm_part_line (org_id, part_id) WHERE part_id IS NOT NULL;

-- ---------------------------------------------------------------- 3. asset_bom_line.part_id becomes a real key
ALTER TABLE app.asset_bom_line ADD CONSTRAINT fk_asset_bom_line_part FOREIGN KEY (org_id, part_id) REFERENCES app.part (org_id, id) NOT VALID;
-- validated only when every existing value names a part; otherwise the key stays NOT VALID (no data is rewritten)
DO $$
BEGIN
  ALTER TABLE app.asset_bom_line VALIDATE CONSTRAINT fk_asset_bom_line_part;
EXCEPTION WHEN foreign_key_violation THEN
  RAISE NOTICE 'M060: app.asset_bom_line holds part_id values that name no part; fk_asset_bom_line_part stays NOT VALID';
END $$;
-- "used on": the assets whose parts list names a part
CREATE INDEX ix_asset_bom_line_part_id ON app.asset_bom_line (org_id, part_id) WHERE part_id IS NOT NULL;

-- ---------------------------------------------------------------- 4. asset.measuring_instrument
ALTER TABLE app.asset ADD COLUMN measuring_instrument boolean NOT NULL DEFAULT false;
