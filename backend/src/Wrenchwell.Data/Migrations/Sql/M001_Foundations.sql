-- M001 Foundations (PDM section 3.1, 4, 12). Hand-written: schemas, privilege baseline, trigger functions.
-- Runs as ww_owner. Roles and database ownership are created before this by the bootstrap step (Wrenchwell.Tools
-- bootstrap, as the bootstrap superuser), which also sets the role search paths.
REVOKE ALL ON SCHEMA public FROM PUBLIC;
CREATE SCHEMA IF NOT EXISTS platform AUTHORIZATION ww_owner;
CREATE SCHEMA IF NOT EXISTS app AUTHORIZATION ww_owner;
CREATE SCHEMA IF NOT EXISTS audit AUTHORIZATION ww_owner;
CREATE SCHEMA IF NOT EXISTS rules AUTHORIZATION ww_owner;
CREATE SCHEMA IF NOT EXISTS reporting AUTHORIZATION ww_owner;
GRANT USAGE ON SCHEMA platform, app, audit, rules, reporting TO ww_app;
GRANT USAGE ON SCHEMA platform TO ww_operator;
ALTER DEFAULT PRIVILEGES FOR ROLE ww_owner REVOKE ALL ON TABLES FROM PUBLIC;
ALTER DEFAULT PRIVILEGES FOR ROLE ww_owner REVOKE ALL ON FUNCTIONS FROM PUBLIC;
ALTER DEFAULT PRIVILEGES FOR ROLE ww_owner REVOKE ALL ON SEQUENCES FROM PUBLIC;

-- Functions that reference tables created by later groups are resolved at first call.
SET LOCAL check_function_bodies = off;

CREATE FUNCTION platform.tg_bump_row_version() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.row_version <> OLD.row_version + 1 THEN
    RAISE EXCEPTION 'stale or invalid row_version (expected %, got %)', OLD.row_version + 1, NEW.row_version USING ERRCODE = '40001';
  END IF;
  NEW.updated_at := now();
  RETURN NEW;
END $$;

CREATE FUNCTION platform.tg_reject_update_delete() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  RAISE EXCEPTION '% on %.% is not permitted (insert-only table)', TG_OP, TG_TABLE_SCHEMA, TG_TABLE_NAME USING ERRCODE = 'WW001';
END $$;

CREATE FUNCTION platform.tg_reject_update() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  RAISE EXCEPTION 'UPDATE on %.% is not permitted (append-only; supersede with a new row)', TG_TABLE_SCHEMA, TG_TABLE_NAME USING ERRCODE = 'WW001';
END $$;

CREATE FUNCTION platform.tg_reject_delete() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  RAISE EXCEPTION 'DELETE on %.% is not permitted (lifecycle status, never deletion)', TG_TABLE_SCHEMA, TG_TABLE_NAME USING ERRCODE = 'WW002';
END $$;

CREATE FUNCTION platform.tg_reject_truncate() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  RAISE EXCEPTION 'TRUNCATE on %.% is not permitted', TG_TABLE_SCHEMA, TG_TABLE_NAME USING ERRCODE = 'WW001';
END $$;

-- id and org_id are immutable on every tenant table; extra columns are passed as trigger arguments
CREATE FUNCTION platform.tg_immutable_keys() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE c text;
BEGIN
  IF NEW.id IS DISTINCT FROM OLD.id OR NEW.org_id IS DISTINCT FROM OLD.org_id THEN
    RAISE EXCEPTION 'id and org_id are immutable on %.%', TG_TABLE_SCHEMA, TG_TABLE_NAME USING ERRCODE = 'WW003';
  END IF;
  FOREACH c IN ARRAY TG_ARGV LOOP
    IF to_jsonb(NEW) -> c IS DISTINCT FROM to_jsonb(OLD) -> c THEN
      RAISE EXCEPTION 'column % is immutable on %.%', c, TG_TABLE_SCHEMA, TG_TABLE_NAME USING ERRCODE = 'WW003';
    END IF;
  END LOOP;
  RETURN NEW;
END $$;

-- named columns are immutable (for example asset.short_code)
CREATE FUNCTION platform.tg_immutable() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE c text;
BEGIN
  FOREACH c IN ARRAY TG_ARGV LOOP
    IF to_jsonb(NEW) -> c IS DISTINCT FROM to_jsonb(OLD) -> c THEN
      RAISE EXCEPTION 'column % is immutable on %.%', c, TG_TABLE_SCHEMA, TG_TABLE_NAME USING ERRCODE = 'WW003';
    END IF;
  END LOOP;
  RETURN NEW;
END $$;

-- IANA time zone validity (platform.organization.default_time_zone, app.site.time_zone)
CREATE FUNCTION platform.tg_valid_time_zone() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE z text := to_jsonb(NEW) ->> TG_ARGV[0];
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_timezone_names WHERE name = z) THEN
    RAISE EXCEPTION 'unknown time zone %', z USING ERRCODE = '23514';
  END IF;
  RETURN NEW;
END $$;

-- delete guard consulted by every retention-governed table that is not 'never deleted' and not a ledger
CREATE FUNCTION rules.tg_guard_retention_delete() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE rt rules.record_type%ROWTYPE;
  rid uuid := (to_jsonb(OLD) ->> 'id')::uuid;
  oid_ uuid := (to_jsonb(OLD) ->> 'org_id')::uuid;
  pr uuid := NULLIF(current_setting('app.purge_record_id', true), '')::uuid;
BEGIN
  SELECT * INTO rt FROM rules.record_type WHERE table_name = TG_TABLE_SCHEMA || '.' || TG_TABLE_NAME;
  IF NOT FOUND OR NOT rt.retention_governed THEN
    RAISE EXCEPTION 'unregistered table %.% in delete guard', TG_TABLE_SCHEMA, TG_TABLE_NAME USING ERRCODE = 'WW002';
  END IF;
  IF rt.follows_record_type_id IS NOT NULL THEN -- child row: governed through its parent record
    rid := (to_jsonb(OLD) ->> rt.follows_column)::uuid;
    SELECT * INTO rt FROM rules.record_type WHERE id = rt.follows_record_type_id;
  END IF;
  IF NOT rt.purge_supported THEN
    RAISE EXCEPTION 'record type % is not purgeable', rt.code USING ERRCODE = 'WW002';
  END IF;
  IF pr IS NULL OR NOT EXISTS (SELECT 1 FROM rules.purge_record p JOIN rules.purge_policy pp ON pp.org_id = p.org_id AND pp.id = p.purge_policy_id
      WHERE p.org_id = oid_ AND p.id = pr AND pp.status = 'approved' AND pp.record_type_id = rt.id) THEN
    RAISE EXCEPTION 'delete refused: no approved purge policy and purge record in context' USING ERRCODE = 'WW002';
  END IF;
  IF NOT EXISTS (SELECT 1 FROM rules.retention_stamp s WHERE s.org_id = oid_ AND s.record_type_id = rt.id AND s.record_id = rid
      AND s.status = 'eligible_kept' AND s.retain_until < current_date) THEN
    RAISE EXCEPTION 'delete refused: record is inside its retention period or not stamped' USING ERRCODE = 'WW002';
  END IF;
  IF EXISTS (SELECT 1 FROM rules.legal_hold h WHERE h.org_id = oid_ AND h.released_at IS NULL
      AND ((h.scope_kind IN ('record','asset','user') AND h.scope_record_id = rid)
        OR (h.scope_kind = 'record_type_range' AND h.scope_record_type_id = rt.id))) THEN
    RAISE EXCEPTION 'delete refused: legal hold' USING ERRCODE = 'WW002';
  END IF;
  RETURN OLD;
END $$;

-- hash-chain gate on audit_event (BEFORE INSERT, row level)
CREATE FUNCTION audit.tg_audit_chain_check() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE h audit.audit_chain_head%ROWTYPE;
BEGIN
  SELECT * INTO h FROM audit.audit_chain_head WHERE org_id = NEW.org_id FOR UPDATE;
  IF NOT FOUND OR NEW.seq <> h.last_seq + 1 OR NEW.prev_hash <> h.last_hash THEN
    RAISE EXCEPTION 'audit chain break for org % at seq %', NEW.org_id, NEW.seq USING ERRCODE = '23514';
  END IF;
  UPDATE audit.audit_chain_head SET last_seq = NEW.seq, last_hash = NEW.row_hash, updated_at = now() WHERE org_id = NEW.org_id;
  RETURN NEW;
END $$;
