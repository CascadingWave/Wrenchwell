-- M042 (Run 3 round R6b: WOM-30, WOM-31, WOM-23 AC3, WOM-49, PEN-13 AC2, WOM-18 AC2; Functional Spec Closeout v1 sections
-- 3, 4, 6.3 and 9.2; R6b contract forks F105 to F111). Additive only; M001-M041 are not edited.
-- Two tenant-owned tables, each with composite primary key (org_id, id), UUIDv7 ids, RLS ENABLE + FORCE with
-- ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE grant, tg_bump_row_version, tg_reject_truncate, the common audit
-- columns, client_time and device_id. Every foreign key carries org_id AND the work order, so a row only ever references
-- rows of its own organization and its own order. Nothing is deleted.
-- 1. app.work_order_addendum (F105; spec 4, SL2, 9.2 rules 2 and 4): a dated correction of a sealed order. seq (1, 2, ...
--    per order, uq_work_order_addendum_seq; the service takes max + 1 and retries on 23505); reason (required, 1 to 1000);
--    target_kind field, time_entry, step, attachment, cost or other, with target_id (required for time_entry, step and
--    attachment) and field_name (required for field); old_value (read from the record by the service, never from the
--    client), new_value and body (each up to 4000); cost_impact_note (up to 1000; informational, the frozen cost is never
--    changed); correction_request_id (the request this addendum files, one addendum per request); created_by is the
--    author; occurred_at (user) and recorded_at (server clock); signature_id (null unless the signature policy asks: a
--    signature OF THIS ADDENDUM on this order, key deferred to commit like M038 item 4). Attachments link through
--    work_order_attachment.addendum_id (item 3). APPEND-ONLY: tg_a_work_order_addendum_frozen rejects every UPDATE and
--    DELETE, for every role (WW001); named tg_a_... so it fires before tg_bump_row_version. ww_app holds SELECT, INSERT and
--    UPDATE (the UPDATE grant only so the trigger, not the grant, answers: WW001 "append-only", never 42501); no DELETE.
-- 2. app.work_order_correction_request (F107; spec 4, SL3, SL4): "Ask for a fix" on a sealed order. target_kind and
--    target_id (as the addendum), requested_by (a user of the organization), reason (1 to 1000), original_value (the
--    target's value when the request is made, read from the record by the service, never from the client) and
--    requested_value (the value the requester asks for), each up to 4000 (F115; WOM-30 AC5), occurred_at and
--    recorded_at; status requested, filed or declined with addendum_id (filed), decline_reason (declined), decided_by and
--    decided_at (both decisions). ck_work_order_correction_request_decision keeps the shape;
--    tg_work_order_correction_request_frozen: the only UPDATE is the decision, requested -> filed or declined, once
--    (WW001 for anything after the decision or any other state move; WW003 for any other column); a filed request names an
--    addendum of the same order whose correction_request_id is this request (23514 naming
--    ck_work_order_correction_request_filed). tg_reject_delete (WW002).
-- Existing tables (additive):
-- 3. app.work_order_attachment.addendum_id (M035 column, no key until now): fk_work_order_attachment_addendum_id
--    (org_id, work_order_id, addendum_id) to an addendum OF THE SAME ORDER, NOT VALID then validated (every existing row is
--    NULL). tg_immutable_keys is re-created with addendum_id added: an attachment never moves into or out of an addendum.
-- 4. app.signature.subject_type gains work_order_addendum (signature_subject_type_check dropped and re-added, same name,
--    NOT VALID then validated: every existing row satisfies the narrower rule).
-- 5. app.tg_work_order_child_sealed (the M030 function behind every tg_work_order_child_sealed / tg_a_work_order_child_sealed
--    trigger) is redefined, CREATE OR REPLACE of the function only; no trigger of M030 to M041 changes. It still reads the
--    parent FOR SHARE and still refuses every insert and update of a child of a closed order (WW001), with exactly these
--    exceptions (spec 9.2 rule 2, F106), decided by TG_TABLE_NAME and TG_OP:
--    a. INSERT of a work_order_addendum row;
--    b. INSERT of a work_order_correction_request row, and the decide UPDATE of one (OLD.status requested, NEW.status filed
--       or declined; the table's own trigger checks the rest);
--    c. INSERT of a work_order_attachment row whose addendum_id is not null (the key makes it an addendum of this order);
--    d. INSERT of a signature row whose subject_type is work_order_addendum, whose subject is an addendum of the same order
--       that already names this signature (work_order_addendum.signature_id = the new signature's id).
--    Unchanged: comments after the seal (app.comment carries no child seal; tg_comment_after_seal_marked, M040), the WO14
--    close (the round and signatures are written before the status UPDATE, M041) and the signature supersede (SG2: the
--    signature's seal trigger fires on INSERT only).
-- WRITE ORDER, addendum on a Closed order (one transaction): (1) INSERT the addendum (with signature_id already set when the
-- policy asks: its key is checked at commit); (2) INSERT each work_order_attachment with addendum_id (after the addendum:
-- the key is immediate); (3) INSERT the signature (subject_type work_order_addendum, subject_id = the addendum id, id =
-- the addendum's signature_id; after the addendum: the seal exception reads it); (4) when filing a correction request,
-- UPDATE the request to filed with addendum_id after (1), the addendum carrying correction_request_id. With EF: the
-- addendum first in its own SaveChanges, then the attachments, the signature and the request decision.
-- WRITE ORDER, reopen (SL5, WO15; the mirror of the M041 close): (1) UPDATE work_order SET status = 'in_progress',
-- reopen_count = reopen_count + 1 (with row_version + 1; updated_at and updated_by may change; NOTHING else: first/last
-- completed and closed times, the cost columns and sealed_regulated stay as they are, tg_work_order_closed_freeze); (2)
-- UPDATE the live work_order_closeout round SET state = 'superseded', superseded_at (allowed now that the order is open;
-- the frozen cost snapshot stays on the round); (3) UPDATE each signed signature of that round (and any order-level one the
-- service supersedes) SET state = 'superseded', superseded_at, supersede_reason, optional superseded_by_event_id (SG2,
-- tg_signature_frozen). Doing (2) before (1) is refused (WW001, the round is sealed while the order is closed).
-- Labour rates (F111): app.labor_rate (M039) is already append-only for its meaning: role_id, rate_per_hour_usd and
-- effective_from never change (tg_immutable_keys, WW003); only active and note change; one active rate per role and date
-- (ux_labor_rate_role_from). Not changed here.
-- The record types work_order_addendum and work_order_correction_request (regulated, following work_order) are registered
-- by SystemSeeder.RegisterRecordTypesAsync (system-seed.json), not here.

-- ---------------------------------------------------------------- 1. work_order_addendum
CREATE TABLE app.work_order_addendum (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  work_order_id uuid NOT NULL,
  seq integer CHECK (seq >= 1) NOT NULL,
  reason text CHECK (char_length(btrim(reason)) BETWEEN 1 AND 1000) NOT NULL,
  target_kind text CHECK (target_kind IN ('field','time_entry','step','attachment','cost','other')) NOT NULL,
  target_id uuid,
  field_name text CHECK (field_name IS NULL OR char_length(btrim(field_name)) BETWEEN 1 AND 100),
  old_value text CHECK (old_value IS NULL OR char_length(old_value) <= 4000),
  new_value text CHECK (new_value IS NULL OR char_length(new_value) <= 4000),
  body text CHECK (body IS NULL OR char_length(btrim(body)) BETWEEN 1 AND 4000),
  cost_impact_note text CHECK (cost_impact_note IS NULL OR char_length(btrim(cost_impact_note)) BETWEEN 1 AND 1000),
  correction_request_id uuid,
  occurred_at timestamptz NOT NULL,
  recorded_at timestamptz DEFAULT now() NOT NULL,
  signature_id uuid,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.work_order_addendum ADD CONSTRAINT pk_work_order_addendum PRIMARY KEY (org_id, id);
-- seq per order; and the key an attachment, a correction request and a signature name the addendum by (order and id)
ALTER TABLE app.work_order_addendum ADD CONSTRAINT uq_work_order_addendum_seq UNIQUE (org_id, work_order_id, seq);
ALTER TABLE app.work_order_addendum ADD CONSTRAINT uq_work_order_addendum_order UNIQUE (org_id, work_order_id, id);
-- spec 4 / SL2: a field correction names the field; a time entry, step or attachment correction names the row
ALTER TABLE app.work_order_addendum ADD CONSTRAINT ck_work_order_addendum_target CHECK (
  (target_kind <> 'field' OR field_name IS NOT NULL)
  AND (target_kind NOT IN ('time_entry','step','attachment') OR target_id IS NOT NULL));
ALTER TABLE app.work_order_addendum ADD CONSTRAINT fk_work_order_addendum_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.work_order_addendum ADD CONSTRAINT fk_work_order_addendum_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
-- the addendum names a signature OF ITSELF (subject_id = the addendum's id) on its own order; checked at commit (M038 item 4)
ALTER TABLE app.work_order_addendum ADD CONSTRAINT fk_work_order_addendum_signature_id FOREIGN KEY (org_id, work_order_id, id, signature_id)
  REFERENCES app.signature (org_id, work_order_id, subject_id, id) DEFERRABLE INITIALLY DEFERRED;
-- one addendum files a given correction request
CREATE UNIQUE INDEX ux_work_order_addendum_correction_request ON app.work_order_addendum (org_id, correction_request_id) WHERE correction_request_id IS NOT NULL;
CREATE INDEX ix_work_order_addendum_signature_id ON app.work_order_addendum (org_id, signature_id) WHERE signature_id IS NOT NULL;
CREATE INDEX ix_work_order_addendum_target_id ON app.work_order_addendum (org_id, target_id) WHERE target_id IS NOT NULL;
ALTER TABLE app.work_order_addendum ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.work_order_addendum FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.work_order_addendum AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.work_order_addendum FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.work_order_addendum TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.work_order_addendum FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.work_order_addendum FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();

-- spec 4 / 9.2: an addendum is append-only; no UPDATE and no DELETE by any role (WW001). Fires first (name order).
CREATE FUNCTION app.tg_work_order_addendum_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  RAISE EXCEPTION 'addendum % is append-only and cannot be % (record another addendum)', OLD.id, lower(TG_OP) || 'd' USING ERRCODE = 'WW001';
END $$;
CREATE TRIGGER tg_a_work_order_addendum_frozen BEFORE UPDATE OR DELETE ON app.work_order_addendum
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_addendum_frozen();
-- the shared seal: the insert is its exception (item 5a); the parent is read FOR SHARE, so a concurrent reopen or close is
-- serialized with the addendum
CREATE TRIGGER tg_a_work_order_child_sealed BEFORE INSERT ON app.work_order_addendum
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_child_sealed();

-- ---------------------------------------------------------------- 2. work_order_correction_request
CREATE TABLE app.work_order_correction_request (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  work_order_id uuid NOT NULL,
  target_kind text CHECK (target_kind IN ('field','time_entry','step','attachment','cost','other')) NOT NULL,
  target_id uuid,
  requested_by uuid NOT NULL,
  reason text CHECK (char_length(btrim(reason)) BETWEEN 1 AND 1000) NOT NULL,
  original_value text CHECK (original_value IS NULL OR char_length(original_value) <= 4000),
  requested_value text CHECK (requested_value IS NULL OR char_length(requested_value) <= 4000),
  occurred_at timestamptz DEFAULT now() NOT NULL,
  recorded_at timestamptz DEFAULT now() NOT NULL,
  status text DEFAULT 'requested' CHECK (status IN ('requested','filed','declined')) NOT NULL,
  addendum_id uuid,
  decided_by uuid,
  decided_at timestamptz,
  decline_reason text CHECK (decline_reason IS NULL OR char_length(btrim(decline_reason)) BETWEEN 1 AND 1000),
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.work_order_correction_request ADD CONSTRAINT pk_work_order_correction_request PRIMARY KEY (org_id, id);
ALTER TABLE app.work_order_correction_request ADD CONSTRAINT uq_work_order_correction_request_order UNIQUE (org_id, work_order_id, id);
-- SL3/SL4: requested has no decision; filed names its addendum, declined its reason; both name who and when
ALTER TABLE app.work_order_correction_request ADD CONSTRAINT ck_work_order_correction_request_decision CHECK (
  (status = 'requested') = (decided_by IS NULL) AND (decided_by IS NULL) = (decided_at IS NULL)
  AND (status = 'filed') = (addendum_id IS NOT NULL)
  AND (status = 'declined') = (decline_reason IS NOT NULL));
ALTER TABLE app.work_order_correction_request ADD CONSTRAINT ck_work_order_correction_request_target CHECK (
  target_kind NOT IN ('time_entry','step','attachment') OR target_id IS NOT NULL);
ALTER TABLE app.work_order_correction_request ADD CONSTRAINT fk_work_order_correction_request_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.work_order_correction_request ADD CONSTRAINT fk_work_order_correction_request_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.work_order_correction_request ADD CONSTRAINT fk_work_order_correction_request_requested_by FOREIGN KEY (org_id, requested_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.work_order_correction_request ADD CONSTRAINT fk_work_order_correction_request_decided_by FOREIGN KEY (org_id, decided_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.work_order_correction_request ADD CONSTRAINT fk_work_order_correction_request_addendum_id FOREIGN KEY (org_id, work_order_id, addendum_id)
  REFERENCES app.work_order_addendum (org_id, work_order_id, id);
CREATE INDEX ix_work_order_correction_request_work_order_id ON app.work_order_correction_request (org_id, work_order_id, status);
CREATE INDEX ix_work_order_correction_request_requested_by ON app.work_order_correction_request (org_id, requested_by);
CREATE INDEX ix_work_order_correction_request_decided_by ON app.work_order_correction_request (org_id, decided_by) WHERE decided_by IS NOT NULL;
CREATE INDEX ix_work_order_correction_request_addendum_id ON app.work_order_correction_request (org_id, addendum_id) WHERE addendum_id IS NOT NULL;
-- the "requested" list a correct holder works from
CREATE INDEX ix_work_order_correction_request_open ON app.work_order_correction_request (org_id, recorded_at) WHERE status = 'requested';
ALTER TABLE app.work_order_correction_request ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.work_order_correction_request FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.work_order_correction_request AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.work_order_correction_request FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.work_order_correction_request TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.work_order_correction_request FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.work_order_correction_request FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.work_order_correction_request FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();

-- SL4: the only change is the decision, requested -> filed or declined, once (WW001); nothing but the decision columns
-- changes (WW003); a filed request names an addendum that files it (23514)
CREATE FUNCTION app.tg_work_order_correction_request_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE decide_cols text[] := ARRAY['status','addendum_id','decided_by','decided_at','decline_reason','row_version','updated_at','updated_by'];
BEGIN
  IF OLD.status <> 'requested' THEN
    RAISE EXCEPTION 'correction request % is % and cannot change', OLD.id, OLD.status USING ERRCODE = 'WW001';
  END IF;
  IF NEW.status NOT IN ('filed','declined') THEN
    RAISE EXCEPTION 'correction request % can only be filed or declined', OLD.id USING ERRCODE = 'WW001';
  END IF;
  IF (to_jsonb(NEW) - decide_cols) IS DISTINCT FROM (to_jsonb(OLD) - decide_cols) THEN
    RAISE EXCEPTION 'correction request %: only the decision may be written', OLD.id USING ERRCODE = 'WW003';
  END IF;
  IF NEW.status = 'filed' AND NOT EXISTS (
       SELECT 1 FROM app.work_order_addendum a
       WHERE a.org_id = NEW.org_id AND a.work_order_id = NEW.work_order_id AND a.id = NEW.addendum_id AND a.correction_request_id = NEW.id) THEN
    RAISE EXCEPTION 'correction request % must be filed by an addendum that names it', OLD.id
      USING ERRCODE = '23514', CONSTRAINT = 'ck_work_order_correction_request_filed';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_work_order_correction_request_frozen BEFORE UPDATE ON app.work_order_correction_request
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_correction_request_frozen();
-- sealed with the order except for its own insert and decision (item 5b); fires first (name order)
CREATE TRIGGER tg_a_work_order_child_sealed BEFORE INSERT OR UPDATE ON app.work_order_correction_request
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_child_sealed();

-- the addendum's link back to the request it files (an addendum and a request of the same order)
ALTER TABLE app.work_order_addendum ADD CONSTRAINT fk_work_order_addendum_correction_request_id FOREIGN KEY (org_id, work_order_id, correction_request_id)
  REFERENCES app.work_order_correction_request (org_id, work_order_id, id);

-- ---------------------------------------------------------------- 3. work_order_attachment.addendum_id
ALTER TABLE app.work_order_attachment ADD CONSTRAINT fk_work_order_attachment_addendum_id FOREIGN KEY (org_id, work_order_id, addendum_id)
  REFERENCES app.work_order_addendum (org_id, work_order_id, id) NOT VALID;
ALTER TABLE app.work_order_attachment VALIDATE CONSTRAINT fk_work_order_attachment_addendum_id;
CREATE INDEX ix_work_order_attachment_addendum_id ON app.work_order_attachment (org_id, addendum_id) WHERE addendum_id IS NOT NULL;
-- an attachment never moves into or out of an addendum
DROP TRIGGER tg_immutable_keys ON app.work_order_attachment;
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order_attachment FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'work_order_id', 'file_id', 'request_attachment_id', 'addendum_id', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 4. signature subject work_order_addendum
ALTER TABLE app.signature DROP CONSTRAINT signature_subject_type_check;
ALTER TABLE app.signature ADD CONSTRAINT signature_subject_type_check CHECK (
  subject_type IN ('work_order','work_order_step','inspection_record','work_order_closeout','work_order_approval','work_order_addendum')) NOT VALID;
ALTER TABLE app.signature VALIDATE CONSTRAINT signature_subject_type_check;

-- ---------------------------------------------------------------- 5. the child seal and its exceptions (F106)
-- the M030 function with the spec 9.2 rule 2 exceptions; every trigger that uses it is unchanged. The parent row is read
-- FOR SHARE so a close or reopen committing at the same moment is serialized with the child write.
CREATE OR REPLACE FUNCTION app.tg_work_order_child_sealed() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE parent_status text;
BEGIN
  SELECT w.status INTO parent_status FROM app.work_order w WHERE w.org_id = NEW.org_id AND w.id = NEW.work_order_id FOR SHARE;
  IF parent_status = 'closed' THEN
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
    END IF;
    RAISE EXCEPTION 'work order % is closed; its % rows cannot change (record an addendum)', NEW.work_order_id, TG_TABLE_NAME USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
