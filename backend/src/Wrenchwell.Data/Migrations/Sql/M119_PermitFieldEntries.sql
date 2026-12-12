-- M119 (Run 12 round R2, Pack A Safety permits; Functional Spec Safety R2 sections 2.1 and 8; Addendum S17 (c), S27; forks F525 to F527).
-- Additive only: M001-M118 and M200-M210 are not edited.
-- app.permit_field_entry (S17c): the append-only values of the post_sign fields of a permit (test results, entrants in and out, problems noted,
-- the work-ended anchor time). An entry never changes and is never deleted (WW002, ck_permit_field_entry_append_only; tg_reject_delete); a
-- correction is a new entry that names the entry it supersedes (an entry of the same permit, composite FK; one correction per entry,
-- ux_permit_field_entry_supersedes). entry_seq counts the entries of one field of one permit from 1 (uq_permit_field_entry_seq; two
-- concurrent writers of the same seq: one wins, the other 23505). actor_kind is human only (S27 backstop, ck_permit_field_entry_actor_kind).
-- entered_at is the database clock (missing: clock_timestamp(); given: within 120 seconds of it, the M111 technical tolerance, else 23514);
-- occurred_at is the person's or device's time of the observation (offline entry) and is not authoritative. An entry on a CANCELLED permit is
-- refused (WW001, ck_permit_field_entry_permit_cancelled): the cancel flow writes its at-cancel entries first and updates the permit status
-- after, in one transaction. The permit row is read FOR SHARE, so a concurrent cancel and entry are serialized (the entry waits for the cancel
-- to commit and is then refused, or the cancel waits for the entry). Entries on a pending, current or expired permit pass the database floor
-- (which fields may be entered when is the service's rule, PermitRules: post_sign fields, current or past end). Not subject to the work order
-- child seal: an expired permit on a closed work order may still be cancelled with its at-cancel entries (F526).
-- Tenant-owned conventions: composite PK (org_id, id), UUIDv7 CHECK, FORCE RLS ww_tenant_isolation, REVOKE ALL FROM PUBLIC, SELECT, INSERT,
-- UPDATE for ww_app (UPDATE so an RLS-filtered statement answers 0 rows; the guard refuses any row it reaches, the K675 pattern), no DELETE,
-- tg_bump_row_version, tg_reject_delete, tg_reject_truncate, tg_immutable_keys, an index on every FK (the permit FK is the leading prefix of
-- uq_permit_field_entry_seq). A row of another organization than the context is left to the policy (42501) by the guard (the K520 pattern).
-- Retention: record type permit_field_entry (system-seed.json: regulated, follows work_order_permit by work_order_permit_id, purge false).
-- Locks: one new, empty table; no existing table is altered.

CREATE TABLE app.permit_field_entry (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  work_order_permit_id uuid NOT NULL,
  field_key text CHECK (field_key ~ '^[a-z][a-z0-9_]{0,59}$') NOT NULL,
  entry_seq integer CHECK (entry_seq >= 1) NOT NULL,
  value jsonb CHECK (jsonb_typeof(value) <> 'null') NOT NULL,
  tester_label text CHECK (tester_label IS NULL OR char_length(btrim(tester_label)) BETWEEN 1 AND 40),
  occurred_at timestamptz,
  entered_at timestamptz DEFAULT clock_timestamp() NOT NULL,
  entered_by uuid NOT NULL,
  actor_kind text DEFAULT 'human' NOT NULL,
  supersedes_entry_id uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.permit_field_entry ADD CONSTRAINT pk_permit_field_entry PRIMARY KEY (org_id, id);
ALTER TABLE app.permit_field_entry ADD CONSTRAINT uq_permit_field_entry_seq UNIQUE (org_id, work_order_permit_id, field_key, entry_seq);
-- the target of the same-permit correction reference (supersedes_entry_id) below
ALTER TABLE app.permit_field_entry ADD CONSTRAINT uq_permit_field_entry_permit_id UNIQUE (org_id, work_order_permit_id, id);
-- S27 backstop: a person only (named, so the service maps it)
ALTER TABLE app.permit_field_entry ADD CONSTRAINT ck_permit_field_entry_actor_kind CHECK (actor_kind = 'human');
ALTER TABLE app.permit_field_entry ADD CONSTRAINT ck_permit_field_entry_not_self CHECK (supersedes_entry_id IS NULL OR supersedes_entry_id <> id);
ALTER TABLE app.permit_field_entry ADD CONSTRAINT fk_permit_field_entry_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.permit_field_entry ADD CONSTRAINT fk_permit_field_entry_work_order_permit_id FOREIGN KEY (org_id, work_order_permit_id) REFERENCES app.work_order_permit (org_id, id);
ALTER TABLE app.permit_field_entry ADD CONSTRAINT fk_permit_field_entry_supersedes_entry_id FOREIGN KEY (org_id, work_order_permit_id, supersedes_entry_id)
  REFERENCES app.permit_field_entry (org_id, work_order_permit_id, id);
ALTER TABLE app.permit_field_entry ADD CONSTRAINT fk_permit_field_entry_entered_by FOREIGN KEY (org_id, entered_by) REFERENCES app.app_user (org_id, id);
-- one correction per entry (two concurrent corrections of the same entry: one wins, the other 23505 -> 409)
CREATE UNIQUE INDEX ux_permit_field_entry_supersedes ON app.permit_field_entry (org_id, supersedes_entry_id) WHERE supersedes_entry_id IS NOT NULL;
CREATE INDEX ix_permit_field_entry_entered_by ON app.permit_field_entry (org_id, entered_by);
ALTER TABLE app.permit_field_entry ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.permit_field_entry FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.permit_field_entry AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.permit_field_entry FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.permit_field_entry TO ww_app;
-- S17c: append-only (WW002); the database clock; no entry on a cancelled permit (WW001)
CREATE FUNCTION app.tg_permit_field_entry_guard() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  permit_status text;
BEGIN
  IF TG_OP = 'UPDATE' THEN
    RAISE EXCEPTION 'permit field entry %: an entry never changes (enter a correction that supersedes it)', OLD.id
      USING ERRCODE = 'WW002', CONSTRAINT = 'ck_permit_field_entry_append_only';
  END IF;
  IF NEW.org_id IS DISTINCT FROM NULLIF(current_setting('app.org_id', true), '')::uuid THEN
    RETURN NEW;
  END IF;
  IF NEW.entered_at IS NULL THEN
    NEW.entered_at := clock_timestamp();
  ELSIF abs(extract(epoch FROM (NEW.entered_at - clock_timestamp()))) > 120 THEN
    RAISE EXCEPTION 'permit field entry %: entered_at must be the database clock', NEW.id USING ERRCODE = 'check_violation';
  END IF;
  SELECT p.status INTO permit_status FROM app.work_order_permit p WHERE p.org_id = NEW.org_id AND p.id = NEW.work_order_permit_id FOR SHARE;
  IF permit_status = 'cancelled' THEN
    RAISE EXCEPTION 'permit field entry %: the permit is cancelled', NEW.id USING ERRCODE = 'WW001', CONSTRAINT = 'ck_permit_field_entry_permit_cancelled';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_permit_field_entry_guard BEFORE INSERT OR UPDATE ON app.permit_field_entry FOR EACH ROW EXECUTE FUNCTION app.tg_permit_field_entry_guard();
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.permit_field_entry FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.permit_field_entry FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.permit_field_entry FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.permit_field_entry FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'work_order_permit_id', 'field_key', 'entry_seq', 'value', 'tester_label', 'occurred_at', 'entered_at', 'entered_by', 'actor_kind', 'supersedes_entry_id',
  'created_at', 'created_by');
