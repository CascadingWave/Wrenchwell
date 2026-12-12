-- M234 (Run 14 round R3, refrigerant restatement pairs; Functional Spec Refrigerant R3 sections 2.6, 2.7, 3.1 and 3.2; REF-24; Addendum
-- RR7, RR11, RC3, RC6, RC16; rulings F1323, F1326, F1352). The spec's proposed number M243 is taken as M234 (RC16). Additive only:
-- M001-M130 and M200-M233 are not edited; one new, empty table.
-- app.refrigerant_restatement: the read model over calculation supersession (PEN-09 as built): one row per (old run, new run) pair of an
-- appliance's leak-rate series, written by the RestatementNoticeJob (or the catch-up) in the same transaction as the notification enqueue.
-- The unique pair (ux_refrigerant_restatement_pair) is the idempotency claim of the notice. Append-only: never edited or deleted by any role
-- (tg_a_refrigerant_restatement_frozen, platform.tg_reject_update_delete WW001; tg_reject_truncate); ww_app holds SELECT and INSERT only.
-- It never writes on a regulated record (F1352) and creates no exceedance record (RR11): it only records what was restated.
-- States (ck_refrigerant_restatement_states): the five result states exceeds, does_not_exceed, unknown, needs_review, not_required, plus
-- provisional_exceeds (F1326, RC6: the presumed-rule-set non-record result). status_changed is the state change, stored once and checked
-- (ck_refrigerant_restatement_status_changed: status_changed = (old_state <> new_state)), so no reader derives it a second way.
-- Rates are exact decimal TEXT (the run's rate_percent_exact, never a float; ck_refrigerant_restatement_rates), null when the state has no
-- number. trigger_kind: late_entry, charge_correction, reversal, catch_up, content; trigger_ref the row that caused it (polymorphic, no FK).
-- recompute_request_id (FK app.calc_recompute_request): the PEN-09 request whose completion produced the pair; required except for a
-- catch_up, content, charge_correction or reversal trigger, which can run outside the recompute queue (F1393: a direct charge correction or
-- reversal with no later run queues no request) (ck_refrigerant_restatement_request; a disclosed fork: spec 2.6 lists
-- the column without saying whether it may be null).
-- Integrity (tg_refrigerant_restatement_check, BEFORE INSERT, 23514 ck_refrigerant_restatement_pair_runs): the new run supersedes the old run
-- (calc_run.supersedes_run_id), both runs are of the same calculation and of the appliance's series key appliance:<asset id> (RC3, F1323).
-- A row of another organization than the context is left to the policy (42501, K520); a missing run is left to the FK (23503).
-- Tenant-owned: composite PK (org_id, id), UUIDv7 CHECK, FORCE RLS ww_tenant_isolation, standard audit columns, an index on every FK.
-- Retention: record type refrigerant_restatement (system-seed.json), module refrigerant, follows asset through appliance_asset_id, not
-- regulated, purge false (spec 2.6).
-- Locks: one new, empty table; no existing table is altered.

CREATE TABLE app.refrigerant_restatement (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  recompute_request_id uuid,
  appliance_asset_id uuid NOT NULL,
  site_id uuid NOT NULL,
  old_run_id uuid NOT NULL,
  new_run_id uuid NOT NULL,
  old_state text NOT NULL,
  new_state text NOT NULL,
  old_rate_exact text,
  new_rate_exact text,
  status_changed boolean NOT NULL,
  trigger_kind text CHECK (trigger_kind IN ('late_entry','charge_correction','reversal','catch_up','content')) NOT NULL,
  trigger_ref uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.refrigerant_restatement ADD CONSTRAINT pk_refrigerant_restatement PRIMARY KEY (org_id, id);
ALTER TABLE app.refrigerant_restatement ADD CONSTRAINT ck_refrigerant_restatement_states CHECK (
  old_state IN ('exceeds','does_not_exceed','unknown','needs_review','not_required','provisional_exceeds')
  AND new_state IN ('exceeds','does_not_exceed','unknown','needs_review','not_required','provisional_exceeds'));
ALTER TABLE app.refrigerant_restatement ADD CONSTRAINT ck_refrigerant_restatement_status_changed CHECK (status_changed = (old_state <> new_state));
-- exact decimal text, never a float notation
ALTER TABLE app.refrigerant_restatement ADD CONSTRAINT ck_refrigerant_restatement_rates CHECK (
  (old_rate_exact IS NULL OR old_rate_exact ~ '^-?[0-9]{1,18}(\.[0-9]{1,24})?$')
  AND (new_rate_exact IS NULL OR new_rate_exact ~ '^-?[0-9]{1,18}(\.[0-9]{1,24})?$'));
ALTER TABLE app.refrigerant_restatement ADD CONSTRAINT ck_refrigerant_restatement_request CHECK (
  recompute_request_id IS NOT NULL OR trigger_kind IN ('catch_up','content','charge_correction','reversal'));
ALTER TABLE app.refrigerant_restatement ADD CONSTRAINT ck_refrigerant_restatement_not_self CHECK (old_run_id <> new_run_id);
ALTER TABLE app.refrigerant_restatement ADD CONSTRAINT fk_refrigerant_restatement_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.refrigerant_restatement ADD CONSTRAINT fk_refrigerant_restatement_recompute_request_id FOREIGN KEY (org_id, recompute_request_id) REFERENCES app.calc_recompute_request (org_id, id);
ALTER TABLE app.refrigerant_restatement ADD CONSTRAINT fk_refrigerant_restatement_appliance_asset_id FOREIGN KEY (org_id, appliance_asset_id) REFERENCES app.asset (org_id, id);
ALTER TABLE app.refrigerant_restatement ADD CONSTRAINT fk_refrigerant_restatement_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.refrigerant_restatement ADD CONSTRAINT fk_refrigerant_restatement_old_run_id FOREIGN KEY (org_id, old_run_id) REFERENCES app.calc_run (org_id, id);
ALTER TABLE app.refrigerant_restatement ADD CONSTRAINT fk_refrigerant_restatement_new_run_id FOREIGN KEY (org_id, new_run_id) REFERENCES app.calc_run (org_id, id);
-- the notice's idempotency claim (also the old run key's index)
CREATE UNIQUE INDEX ux_refrigerant_restatement_pair ON app.refrigerant_restatement (org_id, old_run_id, new_run_id);
CREATE INDEX ix_refrigerant_restatement_new_run_id ON app.refrigerant_restatement (org_id, new_run_id);
CREATE INDEX ix_refrigerant_restatement_recompute_request_id ON app.refrigerant_restatement (org_id, recompute_request_id) WHERE recompute_request_id IS NOT NULL;
-- the appliance's restated list in order (also the appliance key's index)
CREATE INDEX ix_refrigerant_restatement_appliance ON app.refrigerant_restatement (org_id, appliance_asset_id, created_at);
-- the admin list by site (also the site key's index)
CREATE INDEX ix_refrigerant_restatement_site ON app.refrigerant_restatement (org_id, site_id, created_at);
ALTER TABLE app.refrigerant_restatement ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.refrigerant_restatement FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.refrigerant_restatement AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.refrigerant_restatement FROM PUBLIC;
GRANT SELECT, INSERT ON app.refrigerant_restatement TO ww_app; -- append-only: no UPDATE and no DELETE for the app role

-- the pair is a real supersession of one calculation in the appliance's series (23514); a missing run is left to the FK (23503)
CREATE FUNCTION app.tg_refrigerant_restatement_check() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  o app.calc_run%ROWTYPE;
  n app.calc_run%ROWTYPE;
BEGIN
  IF NEW.org_id IS DISTINCT FROM NULLIF(current_setting('app.org_id', true), '')::uuid THEN
    RETURN NEW;
  END IF;
  SELECT * INTO o FROM app.calc_run x WHERE x.org_id = NEW.org_id AND x.id = NEW.old_run_id;
  IF NOT FOUND THEN
    RETURN NEW;
  END IF;
  SELECT * INTO n FROM app.calc_run x WHERE x.org_id = NEW.org_id AND x.id = NEW.new_run_id;
  IF NOT FOUND THEN
    RETURN NEW;
  END IF;
  IF n.supersedes_run_id IS DISTINCT FROM o.id OR n.calculation_name <> o.calculation_name
     OR o.series_key IS DISTINCT FROM ('appliance:' || NEW.appliance_asset_id::text)
     OR n.series_key IS DISTINCT FROM ('appliance:' || NEW.appliance_asset_id::text) THEN
    RAISE EXCEPTION 'refrigerant restatement %: run % does not supersede run % of the same calculation in the series of appliance %',
      NEW.id, NEW.new_run_id, NEW.old_run_id, NEW.appliance_asset_id
      USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_refrigerant_restatement_pair_runs';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_refrigerant_restatement_check BEFORE INSERT ON app.refrigerant_restatement FOR EACH ROW EXECUTE FUNCTION app.tg_refrigerant_restatement_check();
-- a stored pair is never edited or deleted, by any role
CREATE TRIGGER tg_a_refrigerant_restatement_frozen BEFORE UPDATE OR DELETE ON app.refrigerant_restatement FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.refrigerant_restatement FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
