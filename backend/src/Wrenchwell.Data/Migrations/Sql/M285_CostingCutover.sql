-- M285 (Run 16 round R1, INV-14; Functional Spec R1 sections 3.1, 4.1, 4.2, 9.4 and 10; Addendum RE1, RE2, RE8). Additive only: M001-M284 are
-- not edited; one new, empty table and one new FK on app.part_cost (the FK M284 deferred).
-- app.costing_cutover: one row each time an organization's inventory costing method changes ('average' <-> 'fifo'), written in the same
-- transaction as the second administrator's approval of the inventory.stock draft that carried the change (RE1). The latest row of the
-- organization (effective_at DESC, id DESC; ix_costing_cutover_latest) names the method in force; no row means 'average'. Nothing posted
-- is rewritten by a cut-over (RE2): existing stock opens as a lazy opening layer at the then-current average on the part's next posting.
-- Append-only: never updated, deleted or truncated by any role (tg_reject_update WW001, tg_reject_delete WW002, tg_reject_truncate);
-- ww_app holds SELECT and INSERT only.
-- effective_at is the DB clock: DEFAULT now(), and tg_a_costing_cutover_stamp sets it to now() whatever the caller sent (no back-dated
-- cut-over; a post racing the approval reads the latest cut-over inside the part lock, spec 9.5).
-- One cut-over per approved draft: unique (org_id, draft_rule_set_id) (two approvers racing one draft: the second insert gets 23505 ->
-- 409 draft_not_pending, spec 9.4). draft_rule_set_id is the rules.rule_set row that carried the approval (plain uuid, no cross-schema FK).
-- method <> previous_method (a no-change approval writes no cut-over). approved_by is a person of the organization (composite FK).
-- Retention: record type costing_cutover (system-seed.json), module inventory, purge false.
-- Tenant-owned: composite PK (org_id, id), UUIDv7 CHECK, FORCE RLS ww_tenant_isolation, an index on every FK leading with org_id.
-- No SECURITY DEFINER function is added.
-- Applied once through the EF migration history (a plain CREATE TABLE, so the schema-doc generator reads it); a second bootstrap finds M285
-- in the history and runs nothing.
-- Locks: one new, empty table; the FKs take SHARE ROW EXCLUSIVE on platform.organization and app.app_user for an instant; the part_cost FK
-- and its partial index take SHARE ROW EXCLUSIVE / SHARE on app.part_cost briefly (one row per part; fifo_cutover_id is null on every row).

CREATE TABLE app.costing_cutover (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  method text CHECK (method IN ('average','fifo')) NOT NULL,
  previous_method text CHECK (previous_method IN ('average','fifo')) NOT NULL,
  effective_at timestamptz DEFAULT now() NOT NULL,
  approved_by uuid NOT NULL,
  draft_rule_set_id uuid NOT NULL,
  reason text CHECK (char_length(btrim(reason)) BETWEEN 3 AND 500) NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL
);
ALTER TABLE app.costing_cutover ADD CONSTRAINT pk_costing_cutover PRIMARY KEY (org_id, id);
-- one cut-over per approved draft (the approval race guard)
ALTER TABLE app.costing_cutover ADD CONSTRAINT uq_costing_cutover_draft_rule_set UNIQUE (org_id, draft_rule_set_id);
-- a cut-over changes the method
ALTER TABLE app.costing_cutover ADD CONSTRAINT ck_costing_cutover_method_changes CHECK (method <> previous_method);
ALTER TABLE app.costing_cutover ADD CONSTRAINT fk_costing_cutover_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.costing_cutover ADD CONSTRAINT fk_costing_cutover_approved_by FOREIGN KEY (org_id, approved_by) REFERENCES app.app_user (org_id, id);
-- the method in force (latest first) and the history list
CREATE INDEX ix_costing_cutover_latest ON app.costing_cutover (org_id, effective_at DESC, id DESC);
CREATE INDEX ix_costing_cutover_approved_by ON app.costing_cutover (org_id, approved_by);
ALTER TABLE app.costing_cutover ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.costing_cutover FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.costing_cutover AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.costing_cutover FROM PUBLIC;
GRANT SELECT, INSERT ON app.costing_cutover TO ww_app; -- append-only: no UPDATE and no DELETE for the app role

-- effective_at is the DB clock (no back-dated cut-over), whatever the caller sent
CREATE FUNCTION app.tg_costing_cutover_stamp() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  NEW.effective_at := now();
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_costing_cutover_stamp BEFORE INSERT ON app.costing_cutover FOR EACH ROW EXECUTE FUNCTION app.tg_costing_cutover_stamp();
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.costing_cutover FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.costing_cutover FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.costing_cutover FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();

-- the FK M284 deferred: the cut-over a part's open layers belong to
ALTER TABLE app.part_cost ADD CONSTRAINT fk_part_cost_fifo_cutover_id FOREIGN KEY (org_id, fifo_cutover_id) REFERENCES app.costing_cutover (org_id, id);
CREATE INDEX ix_part_cost_fifo_cutover_id ON app.part_cost (org_id, fifo_cutover_id) WHERE fifo_cutover_id IS NOT NULL;
