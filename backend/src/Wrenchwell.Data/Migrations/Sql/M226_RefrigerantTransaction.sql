-- M226 (Run 14 round R1, Pack C HVAC and refrigerant transaction record; Functional Spec Refrigerant R1 sections 2.2, 3.4, 4.5 and 13;
-- Addendum RR5, RR6, RR13, RR28, RC10, RC16; rulings F1300, F1315, F1317, F1322). Additive only: M001-M130 and M200-M225 are not edited.
-- app.refrigerant_transaction (REF-09, REF-10; RR5): a PACK-OWN append-only record of refrigerant added to, recovered from or removed for
-- disposal from one appliance circuit (an asset of class refrigerant_appliance; the service checks the class and that the asset is live).
-- Modelled on app.calc_run (M084): never edited or deleted by any role (tg_a_refrigerant_transaction_frozen, platform.tg_reject_update_delete
-- WW001, owner too; tg_reject_truncate); a reversal is a new row naming reverses_id; a correction is a reversal plus a new row naming
-- corrects_id with a reason (R2, REF-14). NOT app.stock_transaction (no occurred-at, part and bin required, closed CHECK, M059 frozen).
-- Time (RR5, RR13): occurred_at is the instant of the service (12:00 in the site zone when only a date was entered, occurred_time_known
-- false); site_time_zone is the IANA zone used; service_date and recorded_at are set by the BEFORE INSERT stamp trigger
-- (tg_refrigerant_transaction_stamp: recorded_at := now(), the DB clock; service_date := (occurred_at AT TIME ZONE site_time_zone)::date),
-- whatever the client sent (a CHECK cannot hold it: AT TIME ZONE with a column zone is not immutable). The stamp trigger refuses an unknown
-- zone (23514 ck_refrigerant_transaction_site_time_zone, the platform.tg_valid_time_zone test).
-- Quantities (CG6): exact numeric(18,4) pounds, no float anywhere; when pounds and ounces were entered the stored pounds equal
-- pounds + ounces * 0.0625 in exact numeric arithmetic (ck_refrigerant_transaction_entered). full_charge_lb is the full charge in force on
-- service_date (NULL is unknown, never zero, REF-05) and full_charge_history_id the app.attribute_value_history row it came from.
-- Performer stamp (RC10, F1317): performer_user_id or performer_name (a person, REF-09), performer_cert and supervisor_cert JSON objects,
-- supervisor_user_id, stamp_flags; written at insert, never changed (the table takes no UPDATE). These REPLACE the performed_by_user_id and
-- performed_by_name columns of the R1 spec 2.2 table (RC10 wins). R6 swaps in the full stamper; no M274 is needed.
-- Guards (tg_refrigerant_transaction_check, BEFORE INSERT, 23514 ck_refrigerant_transaction_reversal): a reversal has the same appliance,
-- direction, refrigerant type and quantity as the row it names, and never names a row that is itself a reversal; corrects_id and reverses_id
-- are never both set (ck_refrigerant_transaction_reverses_or_corrects); a row is reversed at most once (ux_refrigerant_transaction_reverses).
-- The service paths for reversal and correction are R2 (REF-14); R1 ships the guards so R2 adds no table change.
-- Idempotency (RR28): ux_refrigerant_transaction_operation (org_id, operation_key) WHERE operation_key IS NOT NULL (the
-- uq_stock_transaction_idempotency pattern, M059); a concurrent second insert gets 23505 and the service returns the winner.
-- A person only (actor_kind = 'human', the RR2-style guard on a regulated record). source own, contractor (R2) or import (R7), declared now
-- so no CHECK widening is needed. Columns deliberately NOT here (R2 adds them by an additive migration): reason_code, reason_text,
-- contractor company, documentation, cylinder_id. No calc_run_id (the run links to the row through calc_run.subject_kind/subject_id).
-- A row of another organization than the context is left to the policy (42501) by the stamp and check triggers (the K520 pattern of M212),
-- so a trigger never masks the isolation answer.
-- Tenant-owned: composite PK (org_id, id), UUIDv7 CHECK (the client may send the id, REF-72), FORCE RLS ww_tenant_isolation, SELECT, INSERT
-- only for ww_app (no UPDATE, no DELETE), standard audit columns (the update columns never change because no UPDATE is possible), an index
-- on every FK. Retention: record type refrigerant_transaction (system-seed.json), module refrigerant, event created, purge false, regulated,
-- follows asset through appliance_asset_id; the periods are REF-64 (R6).
-- Locks: one new, empty table; no existing table is altered.

CREATE TABLE app.refrigerant_transaction (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  site_id uuid NOT NULL,
  appliance_asset_id uuid NOT NULL,
  direction text CHECK (direction IN ('add','recover','disposal_removal')) NOT NULL,
  occurred_at timestamptz NOT NULL,
  occurred_time_known boolean DEFAULT true NOT NULL,
  service_date date NOT NULL,
  site_time_zone text CHECK (char_length(site_time_zone) BETWEEN 1 AND 64) NOT NULL,
  recorded_at timestamptz DEFAULT now() NOT NULL,
  late_entry boolean DEFAULT false NOT NULL,
  late_reason text,
  refrigerant_type text CHECK (char_length(refrigerant_type) <= 60 AND char_length(btrim(refrigerant_type)) >= 1) NOT NULL,
  quantity_lb numeric(18,4) CHECK (quantity_lb > 0) NOT NULL,
  entered_pounds numeric(18,4) CHECK (entered_pounds IS NULL OR entered_pounds >= 0),
  entered_ounces numeric(18,4) CHECK (entered_ounces IS NULL OR entered_ounces >= 0),
  full_charge_lb numeric(18,4) CHECK (full_charge_lb IS NULL OR full_charge_lb > 0),
  full_charge_history_id uuid,
  appliance_snapshot jsonb CHECK (jsonb_typeof(appliance_snapshot) = 'object') NOT NULL,
  parts_serviced jsonb DEFAULT '[]'::jsonb CHECK (jsonb_typeof(parts_serviced) = 'array') NOT NULL,
  performer_user_id uuid,
  performer_name text CHECK (performer_name IS NULL OR char_length(btrim(performer_name)) BETWEEN 3 AND 200),
  performer_cert jsonb CHECK (performer_cert IS NULL OR jsonb_typeof(performer_cert) = 'object'),
  supervisor_user_id uuid,
  supervisor_cert jsonb CHECK (supervisor_cert IS NULL OR jsonb_typeof(supervisor_cert) = 'object'),
  stamp_flags text[] DEFAULT '{}'::text[] CHECK (cardinality(stamp_flags) <= 20) NOT NULL,
  work_order_id uuid,
  reverses_id uuid,
  corrects_id uuid,
  source text DEFAULT 'own' CHECK (source IN ('own','contractor','import')) NOT NULL,
  actor_kind text DEFAULT 'human' CHECK (actor_kind = 'human') NOT NULL,
  operation_key text CHECK (operation_key IS NULL OR char_length(operation_key) BETWEEN 8 AND 100),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.refrigerant_transaction ADD CONSTRAINT pk_refrigerant_transaction PRIMARY KEY (org_id, id);
-- a late entry says why (3 to 500 characters, the M030 pattern; written null-safe so a late entry without a reason is refused, and any
-- reason is bounded)
ALTER TABLE app.refrigerant_transaction ADD CONSTRAINT ck_refrigerant_transaction_late_reason CHECK (
  ((NOT late_entry) OR (late_reason IS NOT NULL AND char_length(btrim(late_reason)) BETWEEN 3 AND 500))
  AND (late_reason IS NULL OR char_length(late_reason) <= 500));
-- the stored pounds equal the entry, in exact numeric arithmetic (one ounce is 0.0625 lb)
ALTER TABLE app.refrigerant_transaction ADD CONSTRAINT ck_refrigerant_transaction_entered CHECK (
  (entered_pounds IS NULL AND entered_ounces IS NULL)
  OR quantity_lb = coalesce(entered_pounds, 0) + coalesce(entered_ounces, 0) * 0.0625);
-- REF-09: the work was done by a person (an account or a name)
ALTER TABLE app.refrigerant_transaction ADD CONSTRAINT ck_refrigerant_transaction_performer CHECK (
  performer_user_id IS NOT NULL OR performer_name IS NOT NULL);
-- the snapshot holds JSON strings only (the D3 rule of calc_run); the parts list holds at most 40 objects
ALTER TABLE app.refrigerant_transaction ADD CONSTRAINT ck_refrigerant_transaction_snapshot_strings CHECK (
  NOT jsonb_path_exists(appliance_snapshot, '$.* ? (@.type() != "string")'));
ALTER TABLE app.refrigerant_transaction ADD CONSTRAINT ck_refrigerant_transaction_parts_serviced CHECK (
  jsonb_array_length(parts_serviced) <= 40 AND NOT jsonb_path_exists(parts_serviced, '$[*] ? (@.type() != "object")'));
-- a row is a reversal or a correction or neither, never both; it never names itself
ALTER TABLE app.refrigerant_transaction ADD CONSTRAINT ck_refrigerant_transaction_reverses_or_corrects CHECK (
  reverses_id IS NULL OR corrects_id IS NULL);
ALTER TABLE app.refrigerant_transaction ADD CONSTRAINT ck_refrigerant_transaction_not_self CHECK (
  (reverses_id IS NULL OR reverses_id <> id) AND (corrects_id IS NULL OR corrects_id <> id));
ALTER TABLE app.refrigerant_transaction ADD CONSTRAINT fk_refrigerant_transaction_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.refrigerant_transaction ADD CONSTRAINT fk_refrigerant_transaction_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.refrigerant_transaction ADD CONSTRAINT fk_refrigerant_transaction_appliance_asset_id FOREIGN KEY (org_id, appliance_asset_id) REFERENCES app.asset (org_id, id);
ALTER TABLE app.refrigerant_transaction ADD CONSTRAINT fk_refrigerant_transaction_full_charge_history_id FOREIGN KEY (org_id, full_charge_history_id) REFERENCES app.attribute_value_history (org_id, id);
ALTER TABLE app.refrigerant_transaction ADD CONSTRAINT fk_refrigerant_transaction_performer_user_id FOREIGN KEY (org_id, performer_user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.refrigerant_transaction ADD CONSTRAINT fk_refrigerant_transaction_supervisor_user_id FOREIGN KEY (org_id, supervisor_user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.refrigerant_transaction ADD CONSTRAINT fk_refrigerant_transaction_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.refrigerant_transaction ADD CONSTRAINT fk_refrigerant_transaction_reverses_id FOREIGN KEY (org_id, reverses_id) REFERENCES app.refrigerant_transaction (org_id, id);
ALTER TABLE app.refrigerant_transaction ADD CONSTRAINT fk_refrigerant_transaction_corrects_id FOREIGN KEY (org_id, corrects_id) REFERENCES app.refrigerant_transaction (org_id, id);
-- RR28: one row per client operation; a row is reversed at most once (also the reverses key's index)
CREATE UNIQUE INDEX ux_refrigerant_transaction_operation ON app.refrigerant_transaction (org_id, operation_key) WHERE operation_key IS NOT NULL;
CREATE UNIQUE INDEX ux_refrigerant_transaction_reverses ON app.refrigerant_transaction (org_id, reverses_id) WHERE reverses_id IS NOT NULL;
-- the series order of the leak-rate calculation (also the appliance key's index)
CREATE INDEX ix_refrigerant_transaction_series ON app.refrigerant_transaction (org_id, appliance_asset_id, occurred_at, created_at, id);
-- the site's list by service date (also the site key's index)
CREATE INDEX ix_refrigerant_transaction_site_date ON app.refrigerant_transaction (org_id, site_id, service_date);
CREATE INDEX ix_refrigerant_transaction_work_order_id ON app.refrigerant_transaction (org_id, work_order_id) WHERE work_order_id IS NOT NULL;
CREATE INDEX ix_refrigerant_transaction_full_charge_history_id ON app.refrigerant_transaction (org_id, full_charge_history_id) WHERE full_charge_history_id IS NOT NULL;
CREATE INDEX ix_refrigerant_transaction_performer_user_id ON app.refrigerant_transaction (org_id, performer_user_id) WHERE performer_user_id IS NOT NULL;
CREATE INDEX ix_refrigerant_transaction_supervisor_user_id ON app.refrigerant_transaction (org_id, supervisor_user_id) WHERE supervisor_user_id IS NOT NULL;
CREATE INDEX ix_refrigerant_transaction_corrects_id ON app.refrigerant_transaction (org_id, corrects_id) WHERE corrects_id IS NOT NULL;
ALTER TABLE app.refrigerant_transaction ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.refrigerant_transaction FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.refrigerant_transaction AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.refrigerant_transaction FROM PUBLIC;
GRANT SELECT, INSERT ON app.refrigerant_transaction TO ww_app; -- append-only: no UPDATE and no DELETE for the app role

-- the DB clock and the site-local date, whatever the client sent; an unknown zone is refused (23514)
CREATE FUNCTION app.tg_refrigerant_transaction_stamp() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.org_id IS DISTINCT FROM NULLIF(current_setting('app.org_id', true), '')::uuid THEN
    RETURN NEW;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_timezone_names WHERE name = NEW.site_time_zone) THEN
    RAISE EXCEPTION 'refrigerant transaction %: unknown time zone %', NEW.id, NEW.site_time_zone
      USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_refrigerant_transaction_site_time_zone';
  END IF;
  NEW.recorded_at := now();
  NEW.service_date := (NEW.occurred_at AT TIME ZONE NEW.site_time_zone)::date;
  RETURN NEW;
END $$;

-- a reversal matches the row it names (appliance, direction, type, quantity) and never names a reversal (23514); a missing row is left to
-- the FK (23503)
CREATE FUNCTION app.tg_refrigerant_transaction_check() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE r app.refrigerant_transaction%ROWTYPE;
BEGIN
  IF NEW.org_id IS DISTINCT FROM NULLIF(current_setting('app.org_id', true), '')::uuid THEN
    RETURN NEW;
  END IF;
  IF NEW.reverses_id IS NULL THEN
    RETURN NEW;
  END IF;
  IF NEW.corrects_id IS NOT NULL THEN
    RAISE EXCEPTION 'refrigerant transaction %: a reversal never names a corrected row', NEW.id
      USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_refrigerant_transaction_reverses_or_corrects';
  END IF;
  SELECT * INTO r FROM app.refrigerant_transaction t WHERE t.org_id = NEW.org_id AND t.id = NEW.reverses_id;
  IF NOT FOUND THEN
    RETURN NEW;
  END IF;
  IF r.reverses_id IS NOT NULL THEN
    RAISE EXCEPTION 'refrigerant transaction %: % is itself a reversal and cannot be reversed', NEW.id, NEW.reverses_id
      USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_refrigerant_transaction_reversal';
  END IF;
  IF r.appliance_asset_id <> NEW.appliance_asset_id OR r.direction <> NEW.direction
     OR r.refrigerant_type <> NEW.refrigerant_type OR r.quantity_lb <> NEW.quantity_lb THEN
    RAISE EXCEPTION 'refrigerant transaction %: a reversal has the appliance, direction, type and quantity of the row it reverses (%)', NEW.id, NEW.reverses_id
      USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_refrigerant_transaction_reversal';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_refrigerant_transaction_check BEFORE INSERT ON app.refrigerant_transaction FOR EACH ROW EXECUTE FUNCTION app.tg_refrigerant_transaction_check();
CREATE TRIGGER tg_refrigerant_transaction_stamp BEFORE INSERT ON app.refrigerant_transaction FOR EACH ROW EXECUTE FUNCTION app.tg_refrigerant_transaction_stamp();
-- a stored transaction is never edited or deleted, by any role (RR5)
CREATE TRIGGER tg_a_refrigerant_transaction_frozen BEFORE UPDATE OR DELETE ON app.refrigerant_transaction FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.refrigerant_transaction FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
