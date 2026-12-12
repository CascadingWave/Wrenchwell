-- M113 (Run 12 round R1, Pack A Safety foundation; Functional Spec Safety R1 sections 2.4 and 8; Addendum S5b, S5c, S41; forks F500, F504,
-- F550). Additive only: M001-M112 and M200-M210 are not edited.
-- 1. app.pack_record_link (S5b): a pack record names another record (work order, asset, permit, document, document revision, pack record,
--    inspection, incident, review task) by kind and id. The target's existence and organization are checked by the service (RLS makes a
--    foreign id invisible). One open link per record, kind and target. The kind, target and record never change; the link ends once
--    (ended_at, ended_by and ended_reason set together, never again). Never deleted.
-- 2. app.pack_record_entry (S5c, F504): the repeating rows of a pack record (isolation points, lockout devices, steps, deviations). The
--    fields of an entry never change after insert; only its status moves (status, status_changed_at, status_changed_by, status_reason and
--    the person-given status_occurred_at). ref_entry_id names another entry of the same record (composite FK). actor_kind is human only.
--    post_lock is copied from the layout's entry kind at insert, so the parent check needs no catalog join: an insert or a status change is
--    refused (WW001 ck_pack_record_entry_parent_closed) when the parent is locked (locked_at, M114) or closed (closed_at, or a closing
--    status of its record type's status_list) unless the entry's post_lock is true. The parent row is read FOR SHARE, so a concurrent lock
--    of the parent waits for the entry write or the other way round. recorded_at and status_changed_at are the database clock (missing:
--    set from clock_timestamp(); given: within 120 seconds of it, the M111 technical tolerance, else 23514). Not subject to the work order
--    child seal (a pack record is not a work order child). Never deleted.
-- Both tables: tenant-owned, composite PK (org_id, id), UUIDv7 CHECK, FORCE RLS ww_tenant_isolation, SELECT, INSERT, UPDATE for ww_app (no
-- DELETE), tg_bump_row_version, tg_reject_delete, tg_reject_truncate, tg_immutable_keys (WW003), an index on every FK. A row of another
-- organization than the context is left to the policy (42501) by the guard triggers (the K520 pattern), so a trigger never masks the
-- isolation answer.
-- The parent-lock trigger reads app.pack_record.locked_at, added by M114 in the same release: the function body is resolved at call time,
-- and no entry row can be written before both migrations have run (EF applies M113 and M114 in one migrate).
-- Locks: two new, empty tables; no existing table is altered.

-- ---------------------------------------------------------------- 1. pack_record_link
CREATE TABLE app.pack_record_link (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  pack_record_id uuid NOT NULL,
  link_kind text CHECK (link_kind IN ('work_order','asset','permit','document','document_revision','pack_record','inspection','incident','review_task')) NOT NULL,
  target_id uuid NOT NULL,
  target_revision_no integer CHECK (target_revision_no IS NULL OR target_revision_no >= 1),
  role text CHECK (role IS NULL OR role ~ '^[a-z][a-z0-9_]{0,39}$'),
  ended_at timestamptz,
  ended_by uuid,
  ended_reason text CHECK (ended_reason IS NULL OR char_length(btrim(ended_reason)) BETWEEN 3 AND 500),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.pack_record_link ADD CONSTRAINT pk_pack_record_link PRIMARY KEY (org_id, id);
ALTER TABLE app.pack_record_link ADD CONSTRAINT ck_pack_record_link_ended CHECK ((ended_at IS NULL) = (ended_by IS NULL) AND (ended_at IS NULL) = (ended_reason IS NULL));
ALTER TABLE app.pack_record_link ADD CONSTRAINT ck_pack_record_link_not_self CHECK (link_kind <> 'pack_record' OR target_id <> pack_record_id);
ALTER TABLE app.pack_record_link ADD CONSTRAINT fk_pack_record_link_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.pack_record_link ADD CONSTRAINT fk_pack_record_link_pack_record_id FOREIGN KEY (org_id, pack_record_id) REFERENCES app.pack_record (org_id, id);
ALTER TABLE app.pack_record_link ADD CONSTRAINT fk_pack_record_link_ended_by FOREIGN KEY (org_id, ended_by) REFERENCES app.app_user (org_id, id);
-- one open link per record, kind and target (concurrent adds: one wins, the other 23505 -> 409 link_exists)
CREATE UNIQUE INDEX ux_pack_record_link_open ON app.pack_record_link (org_id, pack_record_id, link_kind, target_id) WHERE ended_at IS NULL;
CREATE INDEX ix_pack_record_link_pack_record_id ON app.pack_record_link (org_id, pack_record_id);
CREATE INDEX ix_pack_record_link_target ON app.pack_record_link (org_id, link_kind, target_id) WHERE ended_at IS NULL;
CREATE INDEX ix_pack_record_link_ended_by ON app.pack_record_link (org_id, ended_by) WHERE ended_by IS NOT NULL;
ALTER TABLE app.pack_record_link ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.pack_record_link FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.pack_record_link AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.pack_record_link FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.pack_record_link TO ww_app;
-- S5b: an UPDATE may only end the link, once (the shared M095 functions, WW001)
CREATE TRIGGER tg_a_pack_record_link_frozen BEFORE UPDATE ON app.pack_record_link FOR EACH ROW EXECUTE FUNCTION app.tg_r3_frozen_except('ended_at', 'ended_by', 'ended_reason');
CREATE TRIGGER tg_b_pack_record_link_write_once BEFORE UPDATE ON app.pack_record_link FOR EACH ROW EXECUTE FUNCTION app.tg_r3_write_once('ended_at', 'ended_by', 'ended_reason');
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.pack_record_link FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.pack_record_link FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.pack_record_link FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.pack_record_link FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'pack_record_id', 'link_kind', 'target_id', 'target_revision_no', 'role', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 2. pack_record_entry
CREATE TABLE app.pack_record_entry (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  pack_record_id uuid NOT NULL,
  entry_kind text CHECK (entry_kind ~ '^[a-z][a-z0-9_]{0,59}$') NOT NULL,
  seq integer CHECK (seq >= 1) NOT NULL,
  fields jsonb DEFAULT '{}' CHECK (jsonb_typeof(fields) = 'object') NOT NULL,
  status text CHECK (status ~ '^[a-z][a-z0-9_]{0,59}$') NOT NULL,
  ref_entry_id uuid,
  post_lock boolean DEFAULT false NOT NULL,
  actor_user_id uuid NOT NULL,
  actor_kind text DEFAULT 'human' CHECK (actor_kind = 'human') NOT NULL,
  occurred_at timestamptz NOT NULL,
  recorded_at timestamptz DEFAULT clock_timestamp() NOT NULL,
  status_changed_at timestamptz,
  status_changed_by uuid,
  status_occurred_at timestamptz,
  status_reason text CHECK (status_reason IS NULL OR char_length(btrim(status_reason)) BETWEEN 3 AND 500),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.pack_record_entry ADD CONSTRAINT pk_pack_record_entry PRIMARY KEY (org_id, id);
ALTER TABLE app.pack_record_entry ADD CONSTRAINT uq_pack_record_entry_seq UNIQUE (org_id, pack_record_id, seq);
-- the target of the same-record reference (ref_entry_id) below
ALTER TABLE app.pack_record_entry ADD CONSTRAINT uq_pack_record_entry_record_id UNIQUE (org_id, pack_record_id, id);
ALTER TABLE app.pack_record_entry ADD CONSTRAINT ck_pack_record_entry_status_change CHECK ((status_changed_at IS NULL) = (status_changed_by IS NULL)
  AND (status_changed_at IS NOT NULL OR (status_reason IS NULL AND status_occurred_at IS NULL)));
ALTER TABLE app.pack_record_entry ADD CONSTRAINT ck_pack_record_entry_not_self CHECK (ref_entry_id IS NULL OR ref_entry_id <> id);
ALTER TABLE app.pack_record_entry ADD CONSTRAINT fk_pack_record_entry_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.pack_record_entry ADD CONSTRAINT fk_pack_record_entry_pack_record_id FOREIGN KEY (org_id, pack_record_id) REFERENCES app.pack_record (org_id, id);
ALTER TABLE app.pack_record_entry ADD CONSTRAINT fk_pack_record_entry_ref_entry_id FOREIGN KEY (org_id, pack_record_id, ref_entry_id) REFERENCES app.pack_record_entry (org_id, pack_record_id, id);
ALTER TABLE app.pack_record_entry ADD CONSTRAINT fk_pack_record_entry_actor_user_id FOREIGN KEY (org_id, actor_user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.pack_record_entry ADD CONSTRAINT fk_pack_record_entry_status_changed_by FOREIGN KEY (org_id, status_changed_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_pack_record_entry_kind ON app.pack_record_entry (org_id, pack_record_id, entry_kind, status);
CREATE INDEX ix_pack_record_entry_ref_entry_id ON app.pack_record_entry (org_id, pack_record_id, ref_entry_id) WHERE ref_entry_id IS NOT NULL;
CREATE INDEX ix_pack_record_entry_actor_user_id ON app.pack_record_entry (org_id, actor_user_id);
CREATE INDEX ix_pack_record_entry_status_changed_by ON app.pack_record_entry (org_id, status_changed_by) WHERE status_changed_by IS NOT NULL;
ALTER TABLE app.pack_record_entry ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.pack_record_entry FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.pack_record_entry AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.pack_record_entry FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.pack_record_entry TO ww_app;
-- S5c / F504: only the status columns change (entry_immutable); a status change names its person; the database clock; the parent lock
CREATE FUNCTION app.tg_pack_record_entry_guard() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  keep text[] := ARRAY['status','status_changed_at','status_changed_by','status_occurred_at','status_reason','updated_at','updated_by','row_version'];
  parent record;
  closing boolean;
BEGIN
  IF NEW.org_id IS DISTINCT FROM NULLIF(current_setting('app.org_id', true), '')::uuid THEN
    RETURN NEW;
  END IF;
  IF TG_OP = 'UPDATE' THEN
    IF (to_jsonb(NEW) - keep) IS DISTINCT FROM (to_jsonb(OLD) - keep) THEN
      RAISE EXCEPTION 'pack record entry %: only its status changes (the fields of an entry are immutable)', OLD.id USING ERRCODE = 'WW001', CONSTRAINT = 'ck_pack_record_entry_immutable';
    END IF;
    IF NEW.status IS NOT DISTINCT FROM OLD.status AND (NEW.status_changed_at, NEW.status_changed_by, NEW.status_occurred_at, NEW.status_reason)
        IS NOT DISTINCT FROM (OLD.status_changed_at, OLD.status_changed_by, OLD.status_occurred_at, OLD.status_reason) THEN
      RETURN NEW;
    END IF;
    IF NEW.status IS NOT DISTINCT FROM OLD.status THEN
      RAISE EXCEPTION 'pack record entry %: the status columns change only with the status', OLD.id USING ERRCODE = 'WW001', CONSTRAINT = 'ck_pack_record_entry_immutable';
    END IF;
    IF NEW.status_changed_by IS NULL THEN
      RAISE EXCEPTION 'pack record entry %: a status change names its person', OLD.id USING ERRCODE = 'WW001', CONSTRAINT = 'ck_pack_record_entry_status_change';
    END IF;
    IF NEW.status_changed_at IS NULL OR NEW.status_changed_at IS NOT DISTINCT FROM OLD.status_changed_at THEN
      NEW.status_changed_at := clock_timestamp();
    ELSIF abs(extract(epoch FROM (NEW.status_changed_at - clock_timestamp()))) > 120 THEN
      RAISE EXCEPTION 'pack record entry %: status_changed_at must be the database clock', OLD.id USING ERRCODE = 'check_violation';
    END IF;
  ELSE
    IF NEW.recorded_at IS NULL THEN
      NEW.recorded_at := clock_timestamp();
    ELSIF abs(extract(epoch FROM (NEW.recorded_at - clock_timestamp()))) > 120 THEN
      RAISE EXCEPTION 'pack record entry %: recorded_at must be the database clock', NEW.id USING ERRCODE = 'check_violation';
    END IF;
    IF NEW.status_changed_at IS NOT NULL OR NEW.status_changed_by IS NOT NULL THEN
      RAISE EXCEPTION 'pack record entry %: a new entry has no status change yet', NEW.id USING ERRCODE = 'WW001', CONSTRAINT = 'ck_pack_record_entry_status_change';
    END IF;
  END IF;
  IF NOT NEW.post_lock THEN
    SELECT p.locked_at, p.closed_at, p.status, p.record_type_id INTO parent FROM app.pack_record p
      WHERE p.org_id = NEW.org_id AND p.id = NEW.pack_record_id FOR SHARE;
    IF FOUND THEN
      SELECT coalesce(jsonb_path_exists(t.status_list, '$[*] ? (@.code == $s && @.closing == true)', jsonb_build_object('s', parent.status)), false)
        INTO closing FROM rules.record_type t WHERE t.id = parent.record_type_id;
      IF parent.locked_at IS NOT NULL OR parent.closed_at IS NOT NULL OR coalesce(closing, false) THEN
        RAISE EXCEPTION 'pack record entry %: the pack record is locked or closed and the entry kind is not post_lock', NEW.id
          USING ERRCODE = 'WW001', CONSTRAINT = 'ck_pack_record_entry_parent_closed';
      END IF;
    END IF;
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_pack_record_entry_guard BEFORE INSERT OR UPDATE ON app.pack_record_entry FOR EACH ROW EXECUTE FUNCTION app.tg_pack_record_entry_guard();
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.pack_record_entry FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.pack_record_entry FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.pack_record_entry FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.pack_record_entry FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'pack_record_id', 'entry_kind', 'seq', 'fields', 'ref_entry_id', 'post_lock', 'actor_user_id', 'actor_kind', 'occurred_at', 'recorded_at', 'created_at', 'created_by');
