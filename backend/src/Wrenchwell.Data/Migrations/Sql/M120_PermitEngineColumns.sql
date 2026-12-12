-- M120 (Run 12 round R2, Pack A Safety permits; Functional Spec Safety R2 section 2.2; Addendum S17 (a) to (m), S18, S28, S34, S37; forks
-- F510, F513, F526, F527). Additive or relaxing only: M001-M119 and M200-M210 are not edited. Each CHECK widening restates the full list.
-- 1. app.permit_template_version (set while draft; frozen after publish by the M099 trigger tg_permit_template_version_frozen, which freezes
--    every column but state and the retire columns, so the new columns need no trigger change): effective_from, anchor_field (key of a
--    datetime post_sign field), min_wait_condition ({field_key, equals | in[]}), cancel_signer_role, duration_required, offline_start_allowed,
--    offline_staleness_minutes (1..1440, required when offline start is allowed, F510 minutes), offline_reason (10..500, required when offline
--    start is allowed on a hard-stop version), retention_days (at least one day; at most one of retention_months and retention_days, S34 hot
--    work 1 day), program_review_months (1..60, S18). That effective_from is not before the publish day, that anchor_field names a datetime
--    post_sign field and that a later version keeps the locked keys are the service's checks (422 codes, R2 spec 5).
-- 2. app.permit_template: pack_template_code (the manifest key of a pack-loaded template, unique per organization when set, never changed:
--    tg_immutable_keys re-created with it next to pack_id, which the loader sets at insert), the mode selector trio selector_group,
--    selector_flag_code and selector_when_flag (S17j, F513; all three or none, ck_permit_template_selector).
-- 3. app.work_order_permit: requested_duration_minutes (1..527040; at most the version's max_duration_minutes, checked by
--    app.work_order_permit_duration_check (23514, ck_work_order_permit_duration_max), a cross-table rule called from the child seal function
--    so the pinned trigger set of the table is unchanged), duration_set_by and duration_set_at (with
--    the duration, ck_work_order_permit_duration_set), cancel_authority_basis (role | administer, only on a cancelled permit) and
--    cancel_override_reason (1..500, exactly when the basis is administer, S17f).
-- 4. Relaxing, disclosed (S37, F526, RS permits): app.tg_work_order_permit_terminal is re-created (CREATE OR REPLACE) so an EXPIRED permit may
--    become cancelled, once, and nothing else: only status, cancelled_at, cancelled_by, cancel_reason, cancel_authority_basis,
--    cancel_override_reason and the row stamps may change in that move (ck_work_order_permit_cancelled keeps cancelled_at, cancelled_by and
--    cancel_reason together). Every other move from expired, and any change of a cancelled permit, stays refused (WW001). The M038 CHECK
--    ck_work_order_permit_expired is relaxed with it (restated): expired_at is required on an expired permit and kept on a cancelled one
--    (the time it went past end), never on a pending or current permit.
--    app.tg_work_order_child_sealed is re-created (the M045 body unchanged) with two more permit exceptions on a CLOSED (not imported) work
--    order: an UPDATE of app.work_order_permit from expired to cancelled with only those columns changing passes (S37); and, ruling F668,
--    an UPDATE from current to expired changing only status, expired_at and the row stamps passes, so the expiry job marks a permit of a
--    sealed order past end (F526). Nothing else on a sealed order becomes writable: no other permit change (a pending permit stays frozen),
--    no new permit, no other child table.
-- 5. CHECK widenings: app.work_order_clock ck_work_order_clock_subject_kind + permit (S17i, D-4: a minimum-wait clock of a permit; subject_id
--    is the permit id, work_order_id null, site_id the permit's site, the M085 companion ck_work_order_clock_subject unchanged);
--    app.reminder_log reminder_log_item_type_check + permit_program_review (S18; the M118 list kept).
-- 6. Retention anchor (F527, S34): no schema change. rules.record_type.trigger_event already admits 'cancelled' (M006) and the policy anchor
--    columns are free text (M090, length only); the anchor source permit.cancelled is code (RetentionAnchors) and the record type of a permit
--    without a work order is seed data (system-seed.json subject_permit).
-- Locks: ADD COLUMN without a default or with a constant default (catalog only since PostgreSQL 11); the CHECK swaps are added NOT VALID and
-- validated after (a short ACCESS EXCLUSIVE lock, a scan without rewrite) on app.work_order_permit, app.work_order_clock and app.reminder_log; the trigger
-- re-creations take a brief lock on app.permit_template; the function replacements take no table lock.

-- ================================================================ 1. app.permit_template_version
ALTER TABLE app.permit_template_version ADD COLUMN effective_from date;
ALTER TABLE app.permit_template_version ADD COLUMN anchor_field text CONSTRAINT ck_permit_template_version_anchor_field CHECK (anchor_field IS NULL OR anchor_field ~ '^[a-z][a-z0-9_]{0,59}$');
ALTER TABLE app.permit_template_version ADD COLUMN min_wait_condition jsonb CONSTRAINT ck_permit_template_version_min_wait_condition CHECK (min_wait_condition IS NULL OR jsonb_typeof(min_wait_condition) = 'object');
ALTER TABLE app.permit_template_version ADD COLUMN cancel_signer_role text CONSTRAINT ck_permit_template_version_cancel_signer_role CHECK (cancel_signer_role IS NULL OR cancel_signer_role ~ '^[a-z][a-z0-9_]{0,59}$');
ALTER TABLE app.permit_template_version ADD COLUMN duration_required boolean DEFAULT false NOT NULL;
ALTER TABLE app.permit_template_version ADD COLUMN offline_start_allowed boolean DEFAULT false NOT NULL;
ALTER TABLE app.permit_template_version ADD COLUMN offline_staleness_minutes integer CONSTRAINT ck_permit_template_version_offline_staleness_range CHECK (offline_staleness_minutes IS NULL OR offline_staleness_minutes BETWEEN 1 AND 1440);
ALTER TABLE app.permit_template_version ADD COLUMN offline_reason text CONSTRAINT ck_permit_template_version_offline_reason_length CHECK (offline_reason IS NULL OR char_length(btrim(offline_reason)) BETWEEN 10 AND 500);
ALTER TABLE app.permit_template_version ADD COLUMN retention_days integer CONSTRAINT ck_permit_template_version_retention_days CHECK (retention_days IS NULL OR retention_days BETWEEN 1 AND 36600);
ALTER TABLE app.permit_template_version ADD COLUMN program_review_months integer CONSTRAINT ck_permit_template_version_program_review_months CHECK (program_review_months IS NULL OR program_review_months BETWEEN 1 AND 60);
-- an offline start names its staleness limit (F510)
ALTER TABLE app.permit_template_version ADD CONSTRAINT ck_permit_template_version_offline_staleness CHECK (NOT offline_start_allowed OR offline_staleness_minutes IS NOT NULL);
-- an offline start on a hard-stop version states why (S28)
ALTER TABLE app.permit_template_version ADD CONSTRAINT ck_permit_template_version_offline_reason CHECK (NOT (offline_start_allowed AND hard_stop IS TRUE) OR offline_reason IS NOT NULL);
-- one retention period: months or days (S34)
ALTER TABLE app.permit_template_version ADD CONSTRAINT ck_permit_template_version_retention_one CHECK (num_nonnulls(retention_months, retention_days) <= 1);

-- ================================================================ 2. app.permit_template
ALTER TABLE app.permit_template ADD COLUMN pack_template_code text CONSTRAINT ck_permit_template_pack_template_code CHECK (
  pack_template_code IS NULL OR (char_length(pack_template_code) BETWEEN 1 AND 120 AND pack_template_code ~ '^[a-z][a-z0-9_]*(\.[a-z0-9_]+)*$'));
ALTER TABLE app.permit_template ADD COLUMN selector_group text CONSTRAINT ck_permit_template_selector_group CHECK (selector_group IS NULL OR selector_group ~ '^[a-z][a-z0-9_]{0,59}$');
ALTER TABLE app.permit_template ADD COLUMN selector_flag_code text CONSTRAINT ck_permit_template_selector_flag_code CHECK (
  selector_flag_code IS NULL OR (char_length(selector_flag_code) BETWEEN 1 AND 120 AND selector_flag_code ~ '^[a-z][a-z0-9_]*(\.[a-z0-9_]+)*$'));
ALTER TABLE app.permit_template ADD COLUMN selector_when_flag boolean;
-- S17j: the selector is a group, the flag that decides, and which value of the flag picks this template; all three or none
ALTER TABLE app.permit_template ADD CONSTRAINT ck_permit_template_selector CHECK (num_nulls(selector_group, selector_flag_code, selector_when_flag) IN (0, 3));
-- one template per manifest key and organization (the loader keeps an existing code; two concurrent loads: one wins, the other 23505)
CREATE UNIQUE INDEX ux_permit_template_pack_template_code ON app.permit_template (org_id, pack_template_code) WHERE pack_template_code IS NOT NULL;
CREATE INDEX ix_permit_template_selector_group ON app.permit_template (org_id, selector_group) WHERE selector_group IS NOT NULL;
-- the pack identity of a template (pack_id, pack_template_code) is set at insert and never changes (WW003)
DROP TRIGGER tg_immutable_keys ON app.permit_template;
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.permit_template FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('pack_id', 'pack_template_code', 'created_at', 'created_by');

-- ================================================================ 3. app.work_order_permit
ALTER TABLE app.work_order_permit ADD COLUMN requested_duration_minutes integer CONSTRAINT ck_work_order_permit_requested_duration CHECK (requested_duration_minutes IS NULL OR requested_duration_minutes BETWEEN 1 AND 527040);
ALTER TABLE app.work_order_permit ADD COLUMN duration_set_by uuid;
ALTER TABLE app.work_order_permit ADD COLUMN duration_set_at timestamptz;
ALTER TABLE app.work_order_permit ADD COLUMN cancel_authority_basis text CONSTRAINT ck_work_order_permit_cancel_authority_basis CHECK (cancel_authority_basis IS NULL OR cancel_authority_basis IN ('role','administer'));
ALTER TABLE app.work_order_permit ADD COLUMN cancel_override_reason text CONSTRAINT ck_work_order_permit_cancel_override_reason CHECK (cancel_override_reason IS NULL OR char_length(btrim(cancel_override_reason)) BETWEEN 1 AND 500);
-- the planner's duration names who set it and when (the three together)
ALTER TABLE app.work_order_permit ADD CONSTRAINT ck_work_order_permit_duration_set CHECK (
  (requested_duration_minutes IS NULL) = (duration_set_by IS NULL) AND (duration_set_by IS NULL) = (duration_set_at IS NULL));
-- S17f: the cancel authority is recorded on a cancelled permit only; an override (permits.administer) carries its reason, and only it does
ALTER TABLE app.work_order_permit ADD CONSTRAINT ck_work_order_permit_cancel_authority CHECK (
  (cancel_authority_basis IS NULL OR status = 'cancelled')
  AND (cancel_override_reason IS NOT NULL) = (cancel_authority_basis IS NOT DISTINCT FROM 'administer'));
ALTER TABLE app.work_order_permit ADD CONSTRAINT fk_work_order_permit_duration_set_by FOREIGN KEY (org_id, duration_set_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_work_order_permit_duration_set_by ON app.work_order_permit (org_id, duration_set_by) WHERE duration_set_by IS NOT NULL;
-- the requested duration is at most the version's maximum (cross-table; 23514). A plain function called by the work order child seal trigger
-- function (which fires on every INSERT and UPDATE of app.work_order_permit), so the table's trigger set is unchanged; a row of another
-- organization than the context is left to the policy (42501)
CREATE FUNCTION app.work_order_permit_duration_check(p app.work_order_permit) RETURNS void LANGUAGE plpgsql AS $$
DECLARE
  max_minutes integer;
BEGIN
  IF p.requested_duration_minutes IS NULL OR p.permit_template_version_id IS NULL
     OR p.org_id IS DISTINCT FROM NULLIF(current_setting('app.org_id', true), '')::uuid THEN
    RETURN;
  END IF;
  SELECT v.max_duration_minutes INTO max_minutes FROM app.permit_template_version v WHERE v.org_id = p.org_id AND v.id = p.permit_template_version_id;
  IF max_minutes IS NOT NULL AND p.requested_duration_minutes > max_minutes THEN
    RAISE EXCEPTION 'work order permit %: the requested duration % minutes exceeds the template maximum % minutes', p.id, p.requested_duration_minutes, max_minutes
      USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_work_order_permit_duration_max';
  END IF;
END $$;
-- executed in the writer's context (the seal trigger function runs as the caller): ww_app only, nothing for PUBLIC
REVOKE ALL ON FUNCTION app.work_order_permit_duration_check(app.work_order_permit) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION app.work_order_permit_duration_check(app.work_order_permit) TO ww_app;

-- ================================================================ 4. the terminal trigger and the child seal (S37, F526; relaxing, disclosed)
-- M038 ck_work_order_permit_expired tied expired_at to status expired exactly; an expired permit that is then cancelled keeps the time it
-- expired (the record of its past-end period), so expired_at is required on an expired permit and allowed on a cancelled one only
ALTER TABLE app.work_order_permit DROP CONSTRAINT ck_work_order_permit_expired;
ALTER TABLE app.work_order_permit ADD CONSTRAINT ck_work_order_permit_expired CHECK (
  (status <> 'expired' OR expired_at IS NOT NULL) AND (expired_at IS NULL OR status IN ('expired','cancelled'))) NOT VALID;
ALTER TABLE app.work_order_permit VALIDATE CONSTRAINT ck_work_order_permit_expired;
-- the M099 rules (pending -> current | cancelled; current -> expired | cancelled; never back to pending; a pending permit never expires) plus
-- exactly one move out of expired: expired -> cancelled, changing only the cancel columns and the row stamps; a cancelled permit never changes
CREATE OR REPLACE FUNCTION app.tg_work_order_permit_terminal() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  cancel_columns text[] := ARRAY['status','cancelled_at','cancelled_by','cancel_reason','cancel_authority_basis','cancel_override_reason','updated_at','updated_by','row_version'];
BEGIN
  IF OLD.status = 'expired' AND NEW.status = 'cancelled' AND NEW.cancelled_at IS NOT NULL
     AND (to_jsonb(NEW) - cancel_columns) IS NOT DISTINCT FROM (to_jsonb(OLD) - cancel_columns) THEN
    RETURN NEW;
  END IF;
  IF OLD.status NOT IN ('pending','current') THEN
    RAISE EXCEPTION 'work order permit % is % and cannot change', OLD.id, OLD.status USING ERRCODE = 'WW001';
  END IF;
  IF OLD.status = 'current' AND NEW.status = 'pending' THEN
    RAISE EXCEPTION 'work order permit % is current and cannot become pending', OLD.id USING ERRCODE = 'WW001';
  END IF;
  IF OLD.status = 'pending' AND NEW.status = 'expired' THEN
    RAISE EXCEPTION 'work order permit % is pending and cannot expire', OLD.id USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;

-- the M045 function with more exceptions: (f) on a CLOSED order, an expired permit of the order may become cancelled, changing only the
-- cancel columns and the row stamps (S37, F526); (f2) on a CLOSED order, a current permit may become expired, changing only status,
-- expired_at and the row stamps (F526, ruling F668); and (g) every permit row written passes the duration check of section 3 (on any order or
-- none: the function fires for app.work_order_permit rows with or without a work order). The exceptions a to e and the imported seal are as
-- in M045.
CREATE OR REPLACE FUNCTION app.tg_work_order_child_sealed() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  parent_status text;
  parent_imported boolean;
  parent_xmin xid;
  cur bigint;
  inserter bigint;
  cancel_columns text[] := ARRAY['status','cancelled_at','cancelled_by','cancel_reason','cancel_authority_basis','cancel_override_reason','updated_at','updated_by','row_version'];
  expire_columns text[] := ARRAY['status','expired_at','updated_at','updated_by','row_version'];
BEGIN
  SELECT w.status, w.imported, w.xmin INTO parent_status, parent_imported, parent_xmin
    FROM app.work_order w WHERE w.org_id = NEW.org_id AND w.id = NEW.work_order_id FOR SHARE;
  IF parent_status = 'closed' OR coalesce(parent_imported, false) THEN
    IF TG_TABLE_NAME = 'work_order_addendum' THEN
      IF TG_OP = 'INSERT' THEN
        RETURN NEW;                                  -- a: an addendum
      END IF;
    ELSIF TG_TABLE_NAME = 'work_order_correction_request' THEN
      IF TG_OP = 'INSERT' THEN
        RETURN NEW;                                  -- b: a correction request
      ELSIF OLD.status = 'requested' AND NEW.status IN ('filed','declined') THEN
        RETURN NEW;                                  -- b: its decision (the table's trigger checks the rest)
      END IF;
    ELSIF TG_TABLE_NAME = 'work_order_attachment' THEN
      IF TG_OP = 'INSERT' AND NEW.addendum_id IS NOT NULL THEN
        RETURN NEW;                                  -- c: a file of an addendum of this order (fk_work_order_attachment_addendum_id)
      END IF;
    ELSIF TG_TABLE_NAME = 'signature' THEN
      IF TG_OP = 'INSERT' AND NEW.subject_type = 'work_order_addendum' AND EXISTS (
           SELECT 1 FROM app.work_order_addendum a
           WHERE a.org_id = NEW.org_id AND a.work_order_id = NEW.work_order_id AND a.id = NEW.subject_id AND a.signature_id = NEW.id) THEN
        RETURN NEW;                                  -- d: the signature an addendum of this order names
      END IF;
    ELSIF TG_TABLE_NAME IN ('work_order_asset','work_order_other_cost') THEN
      IF TG_OP = 'INSERT' AND parent_imported THEN
        -- e: the asset lines and the "Imported total" line of an imported order, in the transaction that loads it (M043:
        -- the order row's xmin widened against this transaction's id; any error of the status lookup means no exception)
        cur := pg_current_xact_id()::text::bigint;
        inserter := cur - age(parent_xmin);
        BEGIN
          IF inserter >= 3 AND pg_xact_status(inserter::text::xid8) = 'in progress' THEN
            RETURN NEW;
          END IF;
        EXCEPTION WHEN others THEN
          NULL;
        END;
      END IF;
    ELSIF TG_TABLE_NAME = 'work_order_permit' THEN
      IF TG_OP = 'UPDATE' AND parent_status = 'closed' AND NOT coalesce(parent_imported, false)
         AND OLD.status = 'expired' AND NEW.status = 'cancelled' AND NEW.cancelled_at IS NOT NULL
         AND (to_jsonb(NEW) - cancel_columns) IS NOT DISTINCT FROM (to_jsonb(OLD) - cancel_columns) THEN
        RETURN NEW;                                  -- f: an expired permit of a closed order is cancelled (S37, F526)
      END IF;
      IF TG_OP = 'UPDATE' AND parent_status = 'closed' AND NOT coalesce(parent_imported, false)
         AND OLD.status = 'current' AND NEW.status = 'expired' AND NEW.expired_at IS NOT NULL
         AND (to_jsonb(NEW) - expire_columns) IS NOT DISTINCT FROM (to_jsonb(OLD) - expire_columns) THEN
        RETURN NEW;                                  -- f2: the expiry job marks a current permit of a closed order expired (F526, F668)
      END IF;
    END IF;
    RAISE EXCEPTION 'work order % is closed or imported; its % rows cannot change (record an addendum)', NEW.work_order_id, TG_TABLE_NAME USING ERRCODE = 'WW001';
  END IF;
  IF TG_TABLE_NAME = 'work_order_permit' THEN
    PERFORM app.work_order_permit_duration_check(NEW);  -- g: the requested duration is at most the version maximum (M120 section 3)
  END IF;
  RETURN NEW;
END $$;

-- ================================================================ 5. CHECK widenings (full lists restated)
ALTER TABLE app.work_order_clock DROP CONSTRAINT ck_work_order_clock_subject_kind;
ALTER TABLE app.work_order_clock ADD CONSTRAINT ck_work_order_clock_subject_kind CHECK (subject_kind IN ('work_order','calc_run','review_task','asset','location','permit')) NOT VALID;
ALTER TABLE app.work_order_clock VALIDATE CONSTRAINT ck_work_order_clock_subject_kind;

ALTER TABLE app.reminder_log DROP CONSTRAINT reminder_log_item_type_check;
ALTER TABLE app.reminder_log ADD CONSTRAINT reminder_log_item_type_check CHECK (
  item_type IN ('pm_instance','pm_cycle','clock','inspection','vendor_insurance_certificate','stock_lot','calibration_record','clock_hours_warning','clock_escalation','qualification',
                'work_order_permit','controlled_document','derived_validity','timed_entry','procedure_pin','permit_program_review')) NOT VALID;
ALTER TABLE app.reminder_log VALIDATE CONSTRAINT reminder_log_item_type_check;
