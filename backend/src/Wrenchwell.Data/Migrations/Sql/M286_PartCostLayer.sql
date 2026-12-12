-- M286 (Run 16 round R1, INV-14a; Functional Spec R1 sections 3.3, 4.2-4.7, 9 and 10; Addendum RE2-RE4, RE8). Additive only: M001-M285 are
-- not edited; one new, empty table.
-- app.part_cost_layer: one FIFO cost layer of a part (organization-wide, RE1): a quantity that entered stock at one unit cost, consumed oldest
-- first (layer_seq, taken from part_cost.next_layer_seq under the part_cost row lock, unique per part). Written only by the ledger post
-- (StockLedger / FifoCosting) under the advisory lock and part_cost FOR UPDATE, in the transaction of the ledger row it belongs to.
-- source_kind: cutover_opening (the lazy opening at the then-current average, no ledger row), receive, opening, return or adjust (each names
-- the ledger row that created it, source_transaction_id; one layer per ledger row). One opening layer per part and cut-over.
-- unit_cost_usd null = unpriced (an issue touching it is costed null, never zero).
-- state: open (remaining > 0), exhausted (remaining = 0) or retired (a later cut-over replaced the layers of this cut-over; remaining kept,
-- never consumed again). A retired layer never changes again.
-- Never edited except the consumption bookkeeping: only remaining_qty, state, updated_at, updated_by and row_version may change
-- (tg_a_part_cost_layer_rules, WW001 ck_part_cost_layer_frozen; the cost, quantity, sequence and source are fixed at insert, INV-14b: no
-- path revises a posted cost). remaining_qty between 0 and original_qty is the database backstop of a concurrent over-consumption (23514 ->
-- 409 stock_changed_retry). Never deleted (tg_reject_delete WW002, no DELETE grant), never truncated; id and org_id immutable.
-- Retention: record type part_cost_layer (system-seed.json), module inventory, follows part through part_id, purge false.
-- Tenant-owned: composite PK (org_id, id), UUIDv7 CHECK, FORCE RLS ww_tenant_isolation, standard audit columns, row_version, an index on
-- every FK leading with org_id. No SECURITY DEFINER function is added.
-- Applied once through the EF migration history (a plain CREATE TABLE, so the schema-doc generator reads it); a second bootstrap finds M286
-- in the history and runs nothing.
-- Locks: one new, empty table; the FKs take SHARE ROW EXCLUSIVE on platform.organization, app.part, app.costing_cutover and
-- app.stock_transaction for an instant.

CREATE TABLE app.part_cost_layer (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  part_id uuid NOT NULL,
  cutover_id uuid NOT NULL,
  layer_seq bigint CHECK (layer_seq >= 1) NOT NULL,
  source_kind text CHECK (source_kind IN ('cutover_opening','receive','opening','return','adjust')) NOT NULL,
  source_transaction_id uuid,
  original_qty numeric(18,4) CHECK (original_qty > 0) NOT NULL,
  remaining_qty numeric(18,4) CHECK (remaining_qty >= 0) NOT NULL,
  unit_cost_usd numeric(14,4) CHECK (unit_cost_usd IS NULL OR unit_cost_usd >= 0),
  state text DEFAULT 'open' CHECK (state IN ('open','exhausted','retired')) NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.part_cost_layer ADD CONSTRAINT pk_part_cost_layer PRIMARY KEY (org_id, id);
-- FIFO order: one sequence number per part
ALTER TABLE app.part_cost_layer ADD CONSTRAINT uq_part_cost_layer_seq UNIQUE (org_id, part_id, layer_seq);
-- the target of the consumption FK (a consumption names a layer of its own part)
ALTER TABLE app.part_cost_layer ADD CONSTRAINT uq_part_cost_layer_part_id_id UNIQUE (org_id, part_id, id);
ALTER TABLE app.part_cost_layer ADD CONSTRAINT ck_part_cost_layer_remaining CHECK (remaining_qty <= original_qty);
-- open holds quantity; exhausted holds none; retired keeps what it held
ALTER TABLE app.part_cost_layer ADD CONSTRAINT ck_part_cost_layer_state_open CHECK (state <> 'open' OR remaining_qty > 0);
ALTER TABLE app.part_cost_layer ADD CONSTRAINT ck_part_cost_layer_state_exhausted CHECK (state <> 'exhausted' OR remaining_qty = 0);
-- only the cut-over opening has no ledger row; every other layer names the row that created it
ALTER TABLE app.part_cost_layer ADD CONSTRAINT ck_part_cost_layer_source CHECK ((source_kind = 'cutover_opening') = (source_transaction_id IS NULL));
ALTER TABLE app.part_cost_layer ADD CONSTRAINT fk_part_cost_layer_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.part_cost_layer ADD CONSTRAINT fk_part_cost_layer_part_id FOREIGN KEY (org_id, part_id) REFERENCES app.part (org_id, id);
ALTER TABLE app.part_cost_layer ADD CONSTRAINT fk_part_cost_layer_cutover_id FOREIGN KEY (org_id, cutover_id) REFERENCES app.costing_cutover (org_id, id);
ALTER TABLE app.part_cost_layer ADD CONSTRAINT fk_part_cost_layer_source_transaction_id FOREIGN KEY (org_id, source_transaction_id) REFERENCES app.stock_transaction (org_id, id);
-- the open layers of a part, oldest first (the consume path and the valuation view)
CREATE INDEX ix_part_cost_layer_open ON app.part_cost_layer (org_id, part_id, layer_seq) WHERE state = 'open';
CREATE INDEX ix_part_cost_layer_cutover_id ON app.part_cost_layer (org_id, cutover_id);
-- one layer per ledger row (serves the source FK and the reversal lookup)
CREATE UNIQUE INDEX ux_part_cost_layer_source_transaction_id ON app.part_cost_layer (org_id, source_transaction_id) WHERE source_transaction_id IS NOT NULL;
-- one opening layer per part and cut-over (the lazy opening runs once)
CREATE UNIQUE INDEX ux_part_cost_layer_cutover_opening ON app.part_cost_layer (org_id, part_id, cutover_id) WHERE source_kind = 'cutover_opening';
ALTER TABLE app.part_cost_layer ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.part_cost_layer FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.part_cost_layer AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.part_cost_layer FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.part_cost_layer TO ww_app; -- never deleted: no DELETE for the app role

-- a layer is never edited: only remaining_qty and state move (with the bookkeeping columns); a retired layer never changes (WW001). Fires first.
CREATE FUNCTION app.tg_part_cost_layer_rules() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep_cols text[] := ARRAY['remaining_qty','state','updated_at','updated_by','row_version'];
BEGIN
  IF (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols)
     OR (OLD.state = 'retired' AND (NEW.remaining_qty, NEW.state) IS DISTINCT FROM (OLD.remaining_qty, OLD.state)) THEN
    RAISE EXCEPTION 'part cost layer % is not edited (only remaining_qty and state move; a retired layer is final)', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_part_cost_layer_frozen';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_part_cost_layer_rules BEFORE UPDATE ON app.part_cost_layer FOR EACH ROW EXECUTE FUNCTION app.tg_part_cost_layer_rules();
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.part_cost_layer FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.part_cost_layer FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.part_cost_layer FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.part_cost_layer FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
