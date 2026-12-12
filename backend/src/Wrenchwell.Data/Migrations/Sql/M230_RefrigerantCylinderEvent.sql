-- M230 (Run 14 round R2, refrigerant cylinder events; Functional Spec Refrigerant R2 sections 2.5 and 3.4; REF-15, REF-16; Addendum RR5,
-- RR13, RC10, RC11, RC16; rulings F1317, F1322, F1348). The spec's proposed number M235 is taken as M230 (RC16). Additive only.
-- app.refrigerant_cylinder_event: a PACK-OWN append-only record of what happened to one cylinder (receive, weigh_out, weigh_in, count,
-- disposition, variance_note). Never edited or deleted by any role (tg_a_refrigerant_cylinder_event_frozen, platform.tg_reject_update_delete
-- WW001, owner too, the M226 pattern and F1315; tg_reject_truncate). A reversal is a new row naming reverses_id that repeats the original's
-- kind, cylinder and every quantity (tg_refrigerant_cylinder_event_check, 23514 ck_refrigerant_cylinder_event_reversal), never names a
-- reversal, and a row is reversed at most once (ux_refrigerant_cylinder_event_reverses); its note (10 to 1000) is the reversal reason.
-- No stock posting is made from this table (stock_transaction_id is an optional link to the INV receipt row).
-- Time (RR5, RR13): occurred_at is the person's instant; site_time_zone is the IANA zone used; service_date and recorded_at are set by the
-- BEFORE INSERT stamp trigger (tg_refrigerant_cylinder_event_stamp: recorded_at := now(); service_date := the site-local date) whatever the
-- client sent; an unknown zone is refused (23514 ck_refrigerant_cylinder_event_site_time_zone). late_entry and late_reason are the
-- service's (DB now() and refrigerant.late_margin_minutes), with the transaction's CHECK.
-- Quantities (CG6): exact numeric(18,4) pounds, no float. net_lb = gross_lb - tare_lb when all three are set. A count stores the snapshot
-- taken at posting: variance_lb = counted_net_lb - expected_net_lb and variance_flag = abs(variance_lb) > tolerance_lb (strict), both
-- checked; the tolerance comes from refrigerant.cylinder_tolerance_oz (RC11) converted exactly by the service.
-- Disposition (REF-16): disposition_code on disposition rows only; a non-held disposition has pounds and a date; returned, reclaimer and sold
-- name the recipient; sold says whether the recipient is a reclaimer, and a sale to a non-reclaimer needs the notice acknowledged.
-- recovery_transaction_id is the recovery this disposition concerns (its FK comes in M231 with the transaction's cylinder FK).
-- Performer stamp (RC10, F1317): performer_user_id or performer_name, performer_cert and supervisor_cert JSON objects, supervisor_user_id,
-- stamp_flags, in the CREATE; written at insert, never changed. Optional here (the event's person is created_by; the R2 stub stamper fills
-- them, R6 swaps in the full stamper).
-- Guards (tg_refrigerant_cylinder_event_check, BEFORE INSERT, 23514): the cylinder is active and of the event's site
-- (ck_refrigerant_cylinder_event_cylinder); a variance note explains a count of the same cylinder (ck_refrigerant_cylinder_event_variance_of);
-- a recovery link names a recover or disposal_removal row (ck_refrigerant_cylinder_event_recovery). A row of another organization than the
-- context is left to the policy (42501, K520); a missing row is left to the FK (23503).
-- Idempotency (RR28): ux_refrigerant_cylinder_event_operation (org_id, operation_key) WHERE operation_key IS NOT NULL.
-- Tenant-owned: composite PK (org_id, id), UUIDv7 CHECK, FORCE RLS ww_tenant_isolation, SELECT and INSERT only for ww_app (no UPDATE, no
-- DELETE), standard audit columns, an index on every FK. Retention: record type refrigerant_cylinder_event (system-seed.json), module
-- refrigerant, follows refrigerant_cylinder through cylinder_id, purge false, regulated (F1348); periods are REF-64 (R6).
-- Locks: one new, empty table; no existing table is altered.

CREATE TABLE app.refrigerant_cylinder_event (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  site_id uuid NOT NULL,
  cylinder_id uuid NOT NULL,
  event_kind text CHECK (event_kind IN ('receive','weigh_out','weigh_in','count','disposition','variance_note')) NOT NULL,
  reverses_id uuid,
  occurred_at timestamptz NOT NULL,
  service_date date NOT NULL,
  site_time_zone text CHECK (char_length(site_time_zone) BETWEEN 1 AND 64) NOT NULL,
  recorded_at timestamptz DEFAULT now() NOT NULL,
  late_entry boolean DEFAULT false NOT NULL,
  late_reason text,
  quantity_lb numeric(18,4) CHECK (quantity_lb IS NULL OR quantity_lb > 0),
  gross_lb numeric(18,4) CHECK (gross_lb IS NULL OR gross_lb >= 0),
  tare_lb numeric(18,4) CHECK (tare_lb IS NULL OR tare_lb >= 0),
  net_lb numeric(18,4) CHECK (net_lb IS NULL OR net_lb >= 0),
  custody_user_id uuid,
  supplier_name text CHECK (supplier_name IS NULL OR (char_length(btrim(supplier_name)) BETWEEN 1 AND 200 AND char_length(supplier_name) <= 200)),
  invoice_ref text CHECK (invoice_ref IS NULL OR (char_length(btrim(invoice_ref)) BETWEEN 1 AND 100 AND char_length(invoice_ref) <= 100)),
  stock_transaction_id uuid,
  expected_net_lb numeric(18,4),
  counted_net_lb numeric(18,4) CHECK (counted_net_lb IS NULL OR counted_net_lb >= 0),
  variance_lb numeric(18,4),
  tolerance_lb numeric(18,4) CHECK (tolerance_lb IS NULL OR tolerance_lb >= 0),
  variance_flag boolean,
  variance_of_id uuid,
  disposition_code text CHECK (disposition_code IS NULL OR disposition_code IN ('held','returned_to_supplier','sent_to_reclaimer','destroyed','sold','other')),
  recipient_name text CHECK (recipient_name IS NULL OR (char_length(btrim(recipient_name)) BETWEEN 1 AND 200 AND char_length(recipient_name) <= 200)),
  recipient_is_reclaimer boolean,
  disposed_on date,
  notice_acknowledged boolean DEFAULT false NOT NULL,
  recovery_transaction_id uuid,
  note text CHECK (note IS NULL OR (char_length(btrim(note)) BETWEEN 3 AND 1000 AND char_length(note) <= 1000)),
  performer_user_id uuid,
  performer_name text CHECK (performer_name IS NULL OR char_length(btrim(performer_name)) BETWEEN 3 AND 200),
  performer_cert jsonb CHECK (performer_cert IS NULL OR jsonb_typeof(performer_cert) = 'object'),
  supervisor_user_id uuid,
  supervisor_cert jsonb CHECK (supervisor_cert IS NULL OR jsonb_typeof(supervisor_cert) = 'object'),
  stamp_flags text[] DEFAULT '{}'::text[] CHECK (cardinality(stamp_flags) <= 20) NOT NULL,
  actor_kind text DEFAULT 'human' CHECK (actor_kind = 'human') NOT NULL,
  operation_key text CHECK (operation_key IS NULL OR char_length(operation_key) BETWEEN 8 AND 100),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.refrigerant_cylinder_event ADD CONSTRAINT pk_refrigerant_cylinder_event PRIMARY KEY (org_id, id);
-- a late entry says why (3 to 500 characters; the M226 rule)
ALTER TABLE app.refrigerant_cylinder_event ADD CONSTRAINT ck_refrigerant_cylinder_event_late_reason CHECK (
  ((NOT late_entry) OR (late_reason IS NOT NULL AND char_length(btrim(late_reason)) BETWEEN 3 AND 500))
  AND (late_reason IS NULL OR char_length(late_reason) <= 500));
-- the weights agree, in exact numeric arithmetic
ALTER TABLE app.refrigerant_cylinder_event ADD CONSTRAINT ck_refrigerant_cylinder_event_weights CHECK (
  gross_lb IS NULL OR tare_lb IS NULL OR net_lb IS NULL OR net_lb = gross_lb - tare_lb);
-- per kind: a receipt has pounds; a count has its whole snapshot, consistent; a disposition has its code (and, unless held, pounds and a
-- date); a variance note names the count and says why
ALTER TABLE app.refrigerant_cylinder_event ADD CONSTRAINT ck_refrigerant_cylinder_event_receive CHECK (
  event_kind <> 'receive' OR quantity_lb IS NOT NULL);
ALTER TABLE app.refrigerant_cylinder_event ADD CONSTRAINT ck_refrigerant_cylinder_event_count CHECK (
  CASE WHEN event_kind = 'count' THEN
    counted_net_lb IS NOT NULL AND expected_net_lb IS NOT NULL AND variance_lb IS NOT NULL AND tolerance_lb IS NOT NULL AND variance_flag IS NOT NULL
    AND variance_lb = counted_net_lb - expected_net_lb AND variance_flag = (abs(variance_lb) > tolerance_lb)
  ELSE
    counted_net_lb IS NULL AND expected_net_lb IS NULL AND variance_lb IS NULL AND tolerance_lb IS NULL AND variance_flag IS NULL
  END);
ALTER TABLE app.refrigerant_cylinder_event ADD CONSTRAINT ck_refrigerant_cylinder_event_disposition CHECK (
  CASE WHEN event_kind = 'disposition' THEN
    disposition_code IS NOT NULL
    AND (disposition_code = 'held' OR (quantity_lb IS NOT NULL AND disposed_on IS NOT NULL))
    AND (disposition_code NOT IN ('returned_to_supplier','sent_to_reclaimer','sold') OR recipient_name IS NOT NULL)
    AND (disposition_code <> 'sold' OR recipient_is_reclaimer IS NOT NULL)
    AND (disposition_code <> 'other' OR note IS NOT NULL)
  ELSE
    disposition_code IS NULL AND recipient_name IS NULL AND recipient_is_reclaimer IS NULL AND disposed_on IS NULL AND recovery_transaction_id IS NULL
  END);
-- REF-16: a sale to a buyer who is not a reclaimer is recorded only with the notice acknowledged
ALTER TABLE app.refrigerant_cylinder_event ADD CONSTRAINT ck_refrigerant_cylinder_event_notice CHECK (
  NOT (disposition_code IS NOT DISTINCT FROM 'sold' AND recipient_is_reclaimer IS NOT DISTINCT FROM false) OR notice_acknowledged);
ALTER TABLE app.refrigerant_cylinder_event ADD CONSTRAINT ck_refrigerant_cylinder_event_variance_note CHECK (
  (event_kind = 'variance_note') = (variance_of_id IS NOT NULL) AND (event_kind <> 'variance_note' OR note IS NOT NULL));
-- a reversal says why (10 to 1000 characters); it never names itself
ALTER TABLE app.refrigerant_cylinder_event ADD CONSTRAINT ck_refrigerant_cylinder_event_reversal_reason CHECK (
  reverses_id IS NULL OR (note IS NOT NULL AND char_length(btrim(note)) >= 10));
ALTER TABLE app.refrigerant_cylinder_event ADD CONSTRAINT ck_refrigerant_cylinder_event_not_self CHECK (
  (reverses_id IS NULL OR reverses_id <> id) AND (variance_of_id IS NULL OR variance_of_id <> id));
ALTER TABLE app.refrigerant_cylinder_event ADD CONSTRAINT fk_refrigerant_cylinder_event_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.refrigerant_cylinder_event ADD CONSTRAINT fk_refrigerant_cylinder_event_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.refrigerant_cylinder_event ADD CONSTRAINT fk_refrigerant_cylinder_event_cylinder_id FOREIGN KEY (org_id, cylinder_id) REFERENCES app.refrigerant_cylinder (org_id, id);
ALTER TABLE app.refrigerant_cylinder_event ADD CONSTRAINT fk_refrigerant_cylinder_event_reverses_id FOREIGN KEY (org_id, reverses_id) REFERENCES app.refrigerant_cylinder_event (org_id, id);
ALTER TABLE app.refrigerant_cylinder_event ADD CONSTRAINT fk_refrigerant_cylinder_event_variance_of_id FOREIGN KEY (org_id, variance_of_id) REFERENCES app.refrigerant_cylinder_event (org_id, id);
ALTER TABLE app.refrigerant_cylinder_event ADD CONSTRAINT fk_refrigerant_cylinder_event_custody_user_id FOREIGN KEY (org_id, custody_user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.refrigerant_cylinder_event ADD CONSTRAINT fk_refrigerant_cylinder_event_stock_transaction_id FOREIGN KEY (org_id, stock_transaction_id) REFERENCES app.stock_transaction (org_id, id);
ALTER TABLE app.refrigerant_cylinder_event ADD CONSTRAINT fk_refrigerant_cylinder_event_performer_user_id FOREIGN KEY (org_id, performer_user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.refrigerant_cylinder_event ADD CONSTRAINT fk_refrigerant_cylinder_event_supervisor_user_id FOREIGN KEY (org_id, supervisor_user_id) REFERENCES app.app_user (org_id, id);
-- RR28: one row per client operation; a row is reversed at most once (also the reverses key's index)
CREATE UNIQUE INDEX ux_refrigerant_cylinder_event_operation ON app.refrigerant_cylinder_event (org_id, operation_key) WHERE operation_key IS NOT NULL;
CREATE UNIQUE INDEX ux_refrigerant_cylinder_event_reverses ON app.refrigerant_cylinder_event (org_id, reverses_id) WHERE reverses_id IS NOT NULL;
-- the cylinder's history in order (also the cylinder key's index)
CREATE INDEX ix_refrigerant_cylinder_event_cylinder ON app.refrigerant_cylinder_event (org_id, cylinder_id, occurred_at);
-- the site's list by service date (also the site key's index)
CREATE INDEX ix_refrigerant_cylinder_event_site_date ON app.refrigerant_cylinder_event (org_id, site_id, service_date);
CREATE INDEX ix_refrigerant_cylinder_event_variance_of_id ON app.refrigerant_cylinder_event (org_id, variance_of_id) WHERE variance_of_id IS NOT NULL;
CREATE INDEX ix_refrigerant_cylinder_event_custody_user_id ON app.refrigerant_cylinder_event (org_id, custody_user_id) WHERE custody_user_id IS NOT NULL;
CREATE INDEX ix_refrigerant_cylinder_event_stock_transaction_id ON app.refrigerant_cylinder_event (org_id, stock_transaction_id) WHERE stock_transaction_id IS NOT NULL;
CREATE INDEX ix_refrigerant_cylinder_event_performer_user_id ON app.refrigerant_cylinder_event (org_id, performer_user_id) WHERE performer_user_id IS NOT NULL;
CREATE INDEX ix_refrigerant_cylinder_event_supervisor_user_id ON app.refrigerant_cylinder_event (org_id, supervisor_user_id) WHERE supervisor_user_id IS NOT NULL;
ALTER TABLE app.refrigerant_cylinder_event ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.refrigerant_cylinder_event FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.refrigerant_cylinder_event AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.refrigerant_cylinder_event FROM PUBLIC;
GRANT SELECT, INSERT ON app.refrigerant_cylinder_event TO ww_app; -- append-only: no UPDATE and no DELETE for the app role

-- the DB clock and the site-local date, whatever the client sent; an unknown zone is refused (23514)
CREATE FUNCTION app.tg_refrigerant_cylinder_event_stamp() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.org_id IS DISTINCT FROM NULLIF(current_setting('app.org_id', true), '')::uuid THEN
    RETURN NEW;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_timezone_names WHERE name = NEW.site_time_zone) THEN
    RAISE EXCEPTION 'refrigerant cylinder event %: unknown time zone %', NEW.id, NEW.site_time_zone
      USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_refrigerant_cylinder_event_site_time_zone';
  END IF;
  NEW.recorded_at := now();
  NEW.service_date := (NEW.occurred_at AT TIME ZONE NEW.site_time_zone)::date;
  RETURN NEW;
END $$;

-- the cylinder is active and of the event's site; a reversal matches the row it names and never names a reversal; a variance note explains a
-- count of the same cylinder; a recovery link names a recovery (23514); a missing row is left to the FK (23503)
CREATE FUNCTION app.tg_refrigerant_cylinder_event_check() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  c app.refrigerant_cylinder%ROWTYPE;
  r app.refrigerant_cylinder_event%ROWTYPE;
  d text;
BEGIN
  IF NEW.org_id IS DISTINCT FROM NULLIF(current_setting('app.org_id', true), '')::uuid THEN
    RETURN NEW;
  END IF;
  SELECT * INTO c FROM app.refrigerant_cylinder x WHERE x.org_id = NEW.org_id AND x.id = NEW.cylinder_id;
  IF FOUND AND (c.status <> 'active' OR c.site_id <> NEW.site_id) THEN
    RAISE EXCEPTION 'refrigerant cylinder event %: cylinder % is not an active cylinder of site %', NEW.id, NEW.cylinder_id, NEW.site_id
      USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_refrigerant_cylinder_event_cylinder';
  END IF;
  IF NEW.reverses_id IS NOT NULL THEN
    SELECT * INTO r FROM app.refrigerant_cylinder_event x WHERE x.org_id = NEW.org_id AND x.id = NEW.reverses_id;
    IF FOUND THEN
      IF r.reverses_id IS NOT NULL THEN
        RAISE EXCEPTION 'refrigerant cylinder event %: % is itself a reversal and cannot be reversed', NEW.id, NEW.reverses_id
          USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_refrigerant_cylinder_event_reversal';
      END IF;
      IF r.event_kind <> NEW.event_kind OR r.cylinder_id <> NEW.cylinder_id
         OR r.quantity_lb IS DISTINCT FROM NEW.quantity_lb OR r.gross_lb IS DISTINCT FROM NEW.gross_lb
         OR r.tare_lb IS DISTINCT FROM NEW.tare_lb OR r.net_lb IS DISTINCT FROM NEW.net_lb
         OR r.counted_net_lb IS DISTINCT FROM NEW.counted_net_lb OR r.expected_net_lb IS DISTINCT FROM NEW.expected_net_lb
         OR r.variance_lb IS DISTINCT FROM NEW.variance_lb OR r.disposition_code IS DISTINCT FROM NEW.disposition_code THEN
        RAISE EXCEPTION 'refrigerant cylinder event %: a reversal has the kind, cylinder and quantities of the row it reverses (%)', NEW.id, NEW.reverses_id
          USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_refrigerant_cylinder_event_reversal';
      END IF;
    END IF;
  END IF;
  IF NEW.variance_of_id IS NOT NULL THEN
    SELECT * INTO r FROM app.refrigerant_cylinder_event x WHERE x.org_id = NEW.org_id AND x.id = NEW.variance_of_id;
    IF FOUND AND (r.event_kind <> 'count' OR r.cylinder_id <> NEW.cylinder_id) THEN
      RAISE EXCEPTION 'refrigerant cylinder event %: % is not a count of the same cylinder', NEW.id, NEW.variance_of_id
        USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_refrigerant_cylinder_event_variance_of';
    END IF;
  END IF;
  IF NEW.recovery_transaction_id IS NOT NULL THEN
    SELECT t.direction INTO d FROM app.refrigerant_transaction t WHERE t.org_id = NEW.org_id AND t.id = NEW.recovery_transaction_id;
    IF FOUND AND d NOT IN ('recover','disposal_removal') THEN
      RAISE EXCEPTION 'refrigerant cylinder event %: % is not a recovery', NEW.id, NEW.recovery_transaction_id
        USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_refrigerant_cylinder_event_recovery';
    END IF;
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_refrigerant_cylinder_event_check BEFORE INSERT ON app.refrigerant_cylinder_event FOR EACH ROW EXECUTE FUNCTION app.tg_refrigerant_cylinder_event_check();
CREATE TRIGGER tg_refrigerant_cylinder_event_stamp BEFORE INSERT ON app.refrigerant_cylinder_event FOR EACH ROW EXECUTE FUNCTION app.tg_refrigerant_cylinder_event_stamp();
-- a stored event is never edited or deleted, by any role (RR5)
CREATE TRIGGER tg_a_refrigerant_cylinder_event_frozen BEFORE UPDATE OR DELETE ON app.refrigerant_cylinder_event FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.refrigerant_cylinder_event FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
