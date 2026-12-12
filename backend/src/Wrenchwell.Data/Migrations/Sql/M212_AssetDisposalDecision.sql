-- M212 (Run 13 round R1, Pack B Fleet foundation; Functional Spec Fleet R1 sections 2.3 to 2.5 and 3.3; Addendum FL5, FL28; rulings F1200,
-- F1224). Additive only: M001-M130 and M200-M211 are not edited.
-- app.asset_disposal_decision (FL5): a person's recorded decision about one blocker of an asset's disposal (a regulated clock, an
-- out-of-service episode or an out-of-service order, F1224) before the asset is disposed: closed_with_reason (the person closes the blocker
-- for the disposal, with a reason of 10 to 500 characters) or ended_by_owner_change. A hold is never decided here (the service answers 422
-- decision_not_allowed). blocker_id names the clock instance, status episode or order by id with no FK (a polymorphic key, kind-checked by
-- the service; RLS makes a foreign id invisible). One decision per blocker (uq_asset_disposal_decision_blocker; a concurrent second decision
-- answers 23505 -> 409). decided_at is the database clock (missing: set from clock_timestamp(); given: within 120 seconds of it, the M111
-- technical tolerance, else 23514). The row is immutable once written: append-only (SELECT, INSERT for ww_app, no UPDATE and no DELETE
-- grant; tg_reject_update WW001, tg_reject_delete WW002, tg_reject_truncate for the owner too; tg_immutable_keys names every business
-- column and tg_bump_row_version is kept for the spec's trigger set, both unreachable while tg_reject_update refuses every update).
-- Tenant-owned: composite PK (org_id, id), UUIDv7 CHECK, FORCE RLS ww_tenant_isolation, an index on every FK. Retention: record type
-- asset_disposal_decision (system-seed.json) follows asset through asset_id, purge false, not regulated. A row of another organization than
-- the context is left to the policy (42501) by the clock guard (the K520 pattern), so a trigger never masks the isolation answer.
-- Locks: one new, empty table; no existing table is altered.

CREATE TABLE app.asset_disposal_decision (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  asset_id uuid NOT NULL,
  blocker_kind text CHECK (blocker_kind IN ('clock','out_of_service','out_of_service_order')) NOT NULL,
  blocker_id uuid NOT NULL,
  decision text CHECK (decision IN ('closed_with_reason','ended_by_owner_change')) NOT NULL,
  reason text CHECK (char_length(btrim(reason)) BETWEEN 10 AND 500) NOT NULL,
  decided_by uuid NOT NULL,
  decided_at timestamptz DEFAULT clock_timestamp() NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.asset_disposal_decision ADD CONSTRAINT pk_asset_disposal_decision PRIMARY KEY (org_id, id);
ALTER TABLE app.asset_disposal_decision ADD CONSTRAINT uq_asset_disposal_decision_blocker UNIQUE (org_id, blocker_kind, blocker_id);
ALTER TABLE app.asset_disposal_decision ADD CONSTRAINT fk_asset_disposal_decision_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.asset_disposal_decision ADD CONSTRAINT fk_asset_disposal_decision_asset_id FOREIGN KEY (org_id, asset_id) REFERENCES app.asset (org_id, id);
ALTER TABLE app.asset_disposal_decision ADD CONSTRAINT fk_asset_disposal_decision_decided_by FOREIGN KEY (org_id, decided_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_asset_disposal_decision_asset_id ON app.asset_disposal_decision (org_id, asset_id);
CREATE INDEX ix_asset_disposal_decision_decided_by ON app.asset_disposal_decision (org_id, decided_by);
ALTER TABLE app.asset_disposal_decision ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.asset_disposal_decision FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.asset_disposal_decision AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.asset_disposal_decision FROM PUBLIC;
GRANT SELECT, INSERT ON app.asset_disposal_decision TO ww_app; -- append-only: no UPDATE and no DELETE for the app role
-- decided_at is the database clock (the M111 technical tolerance of 120 seconds for a given value)
CREATE FUNCTION app.tg_asset_disposal_decision_clock() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.org_id IS DISTINCT FROM NULLIF(current_setting('app.org_id', true), '')::uuid THEN
    RETURN NEW;
  END IF;
  IF NEW.decided_at IS NULL THEN
    NEW.decided_at := clock_timestamp();
  ELSIF abs(extract(epoch FROM (NEW.decided_at - clock_timestamp()))) > 120 THEN
    RAISE EXCEPTION 'asset disposal decision %: decided_at must be the database clock', NEW.id USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_asset_disposal_decision_decided_at';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_asset_disposal_decision_clock BEFORE INSERT ON app.asset_disposal_decision FOR EACH ROW EXECUTE FUNCTION app.tg_asset_disposal_decision_clock();
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.asset_disposal_decision FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.asset_disposal_decision FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.asset_disposal_decision FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.asset_disposal_decision FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.asset_disposal_decision FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'asset_id', 'blocker_kind', 'blocker_id', 'decision', 'reason', 'decided_by', 'decided_at', 'created_at', 'created_by');
