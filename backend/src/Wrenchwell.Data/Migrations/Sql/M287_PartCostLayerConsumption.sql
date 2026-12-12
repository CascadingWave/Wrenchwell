-- M287 (Run 16 round R1, INV-14a; Functional Spec R1 sections 3.4, 4.4-4.6, 9 and 10; Addendum RE3, RE4, RE8). Additive only: M001-M286 are
-- not edited; one new, empty table.
-- app.part_cost_layer_consumption: append-only split of a consuming (or restoring) ledger row over the part's FIFO layers. One row per layer
-- a post touched: quantity_base > 0 consumed (issue, scrap, negative adjust), < 0 restored (the reversal of a consuming row, in reverse
-- order of consumption); never 0. layer_id null = an uncovered shortfall under a negative stock override (RE3), costed at
-- part_cost.last_layer_unit_cost_usd (else the average; null = unpriced). unit_cost_usd is the layer's cost as consumed (null = unpriced).
-- A consumption names a layer of its own part (fk_part_cost_layer_consumption_layer_id on (org_id, part_id, layer_id); a null layer_id is
-- not checked) and the ledger row it splits (transaction_id).
-- Append-only: never updated, deleted or truncated by any role (tg_reject_update WW001, tg_reject_delete WW002, tg_reject_truncate);
-- ww_app holds SELECT and INSERT only. A replayed post (ledger idempotency key, M059) rolls back with its consumption rows (same transaction).
-- Retention: record type part_cost_layer_consumption (system-seed.json), module inventory, follows part through part_id, purge false.
-- Tenant-owned: composite PK (org_id, id), UUIDv7 CHECK, FORCE RLS ww_tenant_isolation, an index on every FK leading with org_id.
-- No SECURITY DEFINER function is added.
-- Applied once through the EF migration history (a plain CREATE TABLE, so the schema-doc generator reads it); a second bootstrap finds M287
-- in the history and runs nothing.
-- Locks: one new, empty table; the FKs take SHARE ROW EXCLUSIVE on platform.organization, app.part, app.part_cost_layer and
-- app.stock_transaction for an instant.

CREATE TABLE app.part_cost_layer_consumption (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  part_id uuid NOT NULL,
  layer_id uuid,
  transaction_id uuid NOT NULL,
  quantity_base numeric(18,4) CHECK (quantity_base <> 0) NOT NULL,
  unit_cost_usd numeric(14,4) CHECK (unit_cost_usd IS NULL OR unit_cost_usd >= 0),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL
);
ALTER TABLE app.part_cost_layer_consumption ADD CONSTRAINT pk_part_cost_layer_consumption PRIMARY KEY (org_id, id);
ALTER TABLE app.part_cost_layer_consumption ADD CONSTRAINT fk_part_cost_layer_consumption_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.part_cost_layer_consumption ADD CONSTRAINT fk_part_cost_layer_consumption_part_id FOREIGN KEY (org_id, part_id) REFERENCES app.part (org_id, id);
ALTER TABLE app.part_cost_layer_consumption ADD CONSTRAINT fk_part_cost_layer_consumption_layer_id FOREIGN KEY (org_id, part_id, layer_id) REFERENCES app.part_cost_layer (org_id, part_id, id);
ALTER TABLE app.part_cost_layer_consumption ADD CONSTRAINT fk_part_cost_layer_consumption_transaction_id FOREIGN KEY (org_id, transaction_id) REFERENCES app.stock_transaction (org_id, id);
-- the split of one ledger row (reversal and cost lookups)
CREATE INDEX ix_part_cost_layer_consumption_transaction_id ON app.part_cost_layer_consumption (org_id, transaction_id);
CREATE INDEX ix_part_cost_layer_consumption_layer_id ON app.part_cost_layer_consumption (org_id, layer_id);
-- the latest consumptions of a part (the cost-layers route, last 50)
CREATE INDEX ix_part_cost_layer_consumption_part_id ON app.part_cost_layer_consumption (org_id, part_id, created_at DESC);
ALTER TABLE app.part_cost_layer_consumption ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.part_cost_layer_consumption FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.part_cost_layer_consumption AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.part_cost_layer_consumption FROM PUBLIC;
GRANT SELECT, INSERT ON app.part_cost_layer_consumption TO ww_app; -- append-only: no UPDATE and no DELETE for the app role
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.part_cost_layer_consumption FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.part_cost_layer_consumption FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.part_cost_layer_consumption FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
