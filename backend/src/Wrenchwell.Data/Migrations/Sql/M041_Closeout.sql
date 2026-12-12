-- M041 (Run 3 round R6a: WOM-03, WOM-18, WOM-20, WOM-28, WOM-29, WOM-41, WOM-47, MOB-24; Functional Spec Closeout v1
-- sections 3, 4, 6, 7, 8, 9.1 and 10.1; R6a contract forks F90 to F102). Additive only; M001-M040 are not edited. The
-- spec's "M033 ... M035" numbering is stale (grounding D25): this is the closeout group, numbered by build order.
-- Two tenant-owned tables, each with composite primary key (org_id, id), UUIDv7 ids, RLS ENABLE + FORCE with
-- ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE grant, tg_bump_row_version, tg_reject_delete (WW002),
-- tg_reject_truncate and tg_immutable_keys, and the common audit columns. Every foreign key carries org_id, so a row only
-- ever references rows of its own organization. Nothing is deleted.
-- 1. app.failure_code (F97; spec 4 and 8.3): the failure lists, one row per code: kind observed_failure, cause, mechanism,
--    failed_component, how_detected or remedy; code (lower-case, immutable) and label (editable); asset_class_id null =
--    generic, else the asset class the code is scoped to; active (retire = active false; a retired code stays on old
--    orders); system (the starter "other" of each kind: it can never be retired, ck_failure_code_system). One code per
--    organization, kind, class and code (uq_failure_code_code, NULLS NOT DISTINCT, so the generic list is unique too).
--    Configuration, not a work order child: not sealed. The starter lists are seeded per organization by the configuration
--    baseline (ConfigBaseline.EnsureFailureCodesAsync, new organizations at provisioning, existing ones by the release
--    upgrade), not here.
-- 2. app.work_order_closeout (spec 3, 4, 6.1, 6.2, 9.1; F92, F93, F96, F102): one row per completion round of an order
--    (round_no 1, then 2 after a return or a reopen; unique per order). level is the order's closeout level at completion;
--    completed_by and completed_at (occurred) with completed_recorded_at (server clock) and the late-entry reason; finding
--    nothing_found or found (explicit, never null); what_was_done and completion_note (up to 2000); verification_mode
--    none, self_certify, separate_verifier or remote_on_call (computed at V1; the only later change is separate_verifier to
--    remote_on_call) with verification_reason and, for self_certify only, self_cert_reason; the completer's and the
--    verifier's signature ids (each a signature OF THIS ROUND on this order, keys deferred to commit like M038 item 4);
--    verifier_user_id and verified_at (occurred) with verified_recorded_at; remote_method_id (config list "Remote
--    verification method") with remote_at; return_reason with returned_by and returned_at; exception_kind null or
--    creator_may_verify (F92); state recorded, awaiting_verification, certified, verified, remote_verified, returned or
--    superseded (6.1) with superseded_at. The per-round cost snapshot (F96): labor_cost, parts_cost (NULL = "Not
--    available", never 0; excluded from the total this run), other_cost, total_cost = labor + other (+ parts once parts
--    carry a cost), currency USD, incomplete_cost and rate_missing_count (time entries without a rate), cost_frozen_at; all
--    null until the close writes them together, then frozen.
--    At the floor: the verifier is never the completer (ck_work_order_closeout_verifier); state and mode agree (recorded =
--    none, certified = self_certify, awaiting/verified/remote_verified/returned = separate_verifier or remote_on_call); a
--    verified round names its verifier, the verifier's signature and the time; a remote round its method and time; a
--    returned round its reason. tg_work_order_closeout_frozen: the state moves only along spec 6.1 (awaiting_verification to
--    verified, remote_verified, returned or superseded; recorded, certified, verified, remote_verified and returned to
--    superseded; superseded is terminal and never changes) (WW001); the signature, verifier, remote, return and exception
--    columns are written once (WW003); the cost columns change only while cost_frozen_at is null (WW003). The completion
--    content (order, round, level, completer, times, finding, texts, reasons) is immutable (tg_immutable_keys, WW003).
--    Sealed with the order: the shared function app.tg_work_order_child_sealed on INSERT and UPDATE, attached here under
--    the name tg_a_work_order_child_sealed so it fires FIRST (PostgreSQL fires BEFORE row triggers in name order): a
--    write to a round of a closed order reports the seal (WW001), never the immutable-content or frozen error (WW003).
--    WRITE ORDER at WO14 (close, V2/V3/V5 and self-certify): every closeout write of the round (state, verifier,
--    signature ids, exception, the cost snapshot) and the signature INSERT happen BEFORE the UPDATE that sets
--    work_order.status = 'closed' in the same transaction (with EF: SaveChanges for the closeout row and the signature
--    first, then a second SaveChanges for the order). After the close nothing of the order or its children may be written
--    in that transaction. The reopen (R6b) is the mirror: the order UPDATE to in_progress first, then the supersede of
--    the round and its signatures.
-- Existing tables (additive):
-- 3. app.work_order_asset (F97; spec 4 and 8.2): observed_failure_id, cause_id, mechanism_id, failed_component_id,
--    how_detected_id and remedy_id, each a failure_code of the organization (keys added NOT VALID, then validated: every
--    existing row is NULL) and of the matching kind (tg_work_order_asset_failure_kind, 23514 naming
--    ck_work_order_asset_failure_kind); *_other_text (1 to 200 characters) for the "Other" free text of each. The line is
--    already sealed with its order (M030), so the failure data is too.
-- 4. app.work_order.sealed_regulated (F91): the "sealed regulated" snapshot written at WO14 (closeout level
--    regulated_inspection or the type setting regulated, AT CLOSE). tg_work_order_closed_freeze is redefined (CREATE OR
--    REPLACE of the M030 function; the trigger is unchanged): a closed order whose sealed_regulated is not null is judged
--    by the snapshot; a closed order with null (closed before M041, or by a path that did not write it) by the M030 live
--    rule. Everything else is as in M030: the only permitted change of a closed, non-regulated order is the reopen (status
--    to in_progress, reopen_count + 1, row_version, updated_at, updated_by); sealed_regulated itself is not a reopen
--    column, so it never changes while the order is closed.
-- 5. app.work_order_status_event.implicit_start (F99; spec 11): true on the started event that the first result or Mark
--    complete performs implicitly (only on a start transition). Default false, so every existing row keeps its meaning;
--    the table stays append-only.
-- 6. app.asset_status_event (F101; spec 10.1): an out-of-service episode taken on an order is a row with source
--    out_of_service AND its work_order_id. M039's ck_asset_status_event_work_order allowed an order only with source
--    work_order; it is dropped and re-added widened (an order exactly when the source is work_order or out_of_service),
--    NOT VALID then validated (every existing row satisfies the narrower rule, so the wider one too). The M039 key
--    fk_asset_status_event_work_order_asset still holds: the asset of such a row is a line of that order. signoff_ref
--    (M008, plain uuid, no key) carries the return-to-service signature id; the table is append-only (no UPDATE grant,
--    tg_reject_update), so signoff_ref is written on the INSERT of the in_service row, never set later.
-- Rule set workorders.closeout, the config list "Remote verification method", the starter failure codes and the record
-- types (work_order_closeout following work_order; failure_code configuration, not purgeable) are seeded by SystemSeeder
-- and the configuration baseline, not here.

-- ---------------------------------------------------------------- 1. failure_code
CREATE TABLE app.failure_code (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  kind text CHECK (kind IN ('observed_failure','cause','mechanism','failed_component','how_detected','remedy')) NOT NULL,
  code text CHECK (code ~ '^[a-z0-9_]{1,60}$') NOT NULL,
  label text CHECK (char_length(btrim(label)) BETWEEN 1 AND 100) NOT NULL,
  asset_class_id uuid,
  active boolean DEFAULT true NOT NULL,
  system boolean DEFAULT false NOT NULL,
  sort_order integer DEFAULT 0 CHECK (sort_order >= 0) NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.failure_code ADD CONSTRAINT pk_failure_code PRIMARY KEY (org_id, id);
-- one code per organization, kind and class (the generic list, class null, is unique too)
ALTER TABLE app.failure_code ADD CONSTRAINT uq_failure_code_code UNIQUE NULLS NOT DISTINCT (org_id, kind, asset_class_id, code);
-- a system code (the starter "other") is never retired
ALTER TABLE app.failure_code ADD CONSTRAINT ck_failure_code_system CHECK (active OR NOT system);
ALTER TABLE app.failure_code ADD CONSTRAINT fk_failure_code_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.failure_code ADD CONSTRAINT fk_failure_code_asset_class_id FOREIGN KEY (org_id, asset_class_id) REFERENCES app.asset_class (org_id, id);
CREATE INDEX ix_failure_code_kind ON app.failure_code (org_id, kind, sort_order) WHERE active;
CREATE INDEX ix_failure_code_asset_class_id ON app.failure_code (org_id, asset_class_id) WHERE asset_class_id IS NOT NULL;
ALTER TABLE app.failure_code ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.failure_code FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.failure_code AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.failure_code FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.failure_code TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.failure_code FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.failure_code FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.failure_code FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
-- a code keeps its meaning on old orders: kind, code, class and the system flag never change (the label may)
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.failure_code FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'kind', 'code', 'asset_class_id', 'system', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 2. work_order_closeout
CREATE TABLE app.work_order_closeout (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  work_order_id uuid NOT NULL,
  round_no integer CHECK (round_no >= 1) NOT NULL,
  level text CHECK (level IN ('routine','breakdown','safety_critical','regulated_inspection')) NOT NULL,
  completed_by uuid NOT NULL,
  completed_at timestamptz NOT NULL,
  completed_recorded_at timestamptz DEFAULT now() NOT NULL,
  late_entry boolean DEFAULT false NOT NULL,
  late_reason text CHECK (late_reason IS NULL OR char_length(btrim(late_reason)) BETWEEN 1 AND 1000),
  finding text CHECK (finding IN ('nothing_found','found')) NOT NULL,
  what_was_done text CHECK (what_was_done IS NULL OR char_length(btrim(what_was_done)) BETWEEN 1 AND 2000),
  completion_note text CHECK (completion_note IS NULL OR char_length(btrim(completion_note)) BETWEEN 1 AND 2000),
  verification_mode text CHECK (verification_mode IN ('none','self_certify','separate_verifier','remote_on_call')) NOT NULL,
  verification_reason text CHECK (verification_reason IS NULL OR char_length(btrim(verification_reason)) BETWEEN 1 AND 500),
  self_cert_reason text CHECK (self_cert_reason IS NULL OR char_length(btrim(self_cert_reason)) BETWEEN 1 AND 1000),
  completer_signature_id uuid,
  verifier_user_id uuid,
  verifier_signature_id uuid,
  verified_at timestamptz,
  verified_recorded_at timestamptz,
  remote_method_id uuid,
  remote_at timestamptz,
  return_reason text CHECK (return_reason IS NULL OR char_length(btrim(return_reason)) BETWEEN 1 AND 1000),
  returned_by uuid,
  returned_at timestamptz,
  exception_kind text CHECK (exception_kind IS NULL OR exception_kind IN ('creator_may_verify')),
  state text CHECK (state IN ('recorded','awaiting_verification','certified','verified','remote_verified','returned','superseded')) NOT NULL,
  superseded_at timestamptz,
  labor_cost numeric(14,2) CHECK (labor_cost IS NULL OR labor_cost >= 0),
  parts_cost numeric(14,2) CHECK (parts_cost IS NULL OR parts_cost >= 0),
  other_cost numeric(14,2) CHECK (other_cost IS NULL OR other_cost >= 0),
  total_cost numeric(14,2) CHECK (total_cost IS NULL OR total_cost >= 0),
  currency text DEFAULT 'USD' CHECK (currency = 'USD') NOT NULL,
  incomplete_cost boolean DEFAULT false NOT NULL,
  rate_missing_count integer CHECK (rate_missing_count IS NULL OR rate_missing_count >= 0),
  cost_frozen_at timestamptz,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.work_order_closeout ADD CONSTRAINT pk_work_order_closeout PRIMARY KEY (org_id, id);
ALTER TABLE app.work_order_closeout ADD CONSTRAINT uq_work_order_closeout_round UNIQUE (org_id, work_order_id, round_no);
ALTER TABLE app.work_order_closeout ADD CONSTRAINT ck_work_order_closeout_late CHECK (late_entry = (late_reason IS NOT NULL));
-- 6.2: the reason of a self-certification, and only there
ALTER TABLE app.work_order_closeout ADD CONSTRAINT ck_work_order_closeout_self_cert CHECK ((verification_mode = 'self_certify') = (self_cert_reason IS NOT NULL));
-- 6.1 under 6.2: the state agrees with the verification mode
ALTER TABLE app.work_order_closeout ADD CONSTRAINT ck_work_order_closeout_mode CHECK (
  (state <> 'recorded' OR verification_mode = 'none')
  AND (state <> 'certified' OR verification_mode = 'self_certify')
  AND (state NOT IN ('awaiting_verification','verified','remote_verified','returned') OR verification_mode IN ('separate_verifier','remote_on_call')));
-- WOM-29 / WOM-41 AC2 at the floor: whoever completed the round never verifies it
ALTER TABLE app.work_order_closeout ADD CONSTRAINT ck_work_order_closeout_verifier CHECK (verifier_user_id IS NULL OR verifier_user_id <> completed_by);
-- V2/V3: a verification names who, when and the verifier's signature
ALTER TABLE app.work_order_closeout ADD CONSTRAINT ck_work_order_closeout_verified CHECK (
  (verifier_user_id IS NULL) = (verified_at IS NULL)
  AND (state NOT IN ('verified','remote_verified') OR (verifier_user_id IS NOT NULL AND verifier_signature_id IS NOT NULL)));
-- V3: a remote verification carries its method and time
ALTER TABLE app.work_order_closeout ADD CONSTRAINT ck_work_order_closeout_remote CHECK (
  (remote_method_id IS NULL) = (remote_at IS NULL) AND (state <> 'remote_verified' OR remote_method_id IS NOT NULL));
-- V4: a return carries its reason, who and when (all three or none)
ALTER TABLE app.work_order_closeout ADD CONSTRAINT ck_work_order_closeout_returned CHECK (
  (return_reason IS NULL) = (returned_at IS NULL) AND (returned_at IS NULL) = (returned_by IS NULL)
  AND (state <> 'returned' OR return_reason IS NOT NULL));
-- F92: the creator exception is recorded on a verification only
ALTER TABLE app.work_order_closeout ADD CONSTRAINT ck_work_order_closeout_exception CHECK (exception_kind IS NULL OR verifier_user_id IS NOT NULL);
-- V6: a superseded round carries when
ALTER TABLE app.work_order_closeout ADD CONSTRAINT ck_work_order_closeout_superseded CHECK ((state = 'superseded') = (superseded_at IS NOT NULL));
-- F96 / 9.1: the snapshot is written whole (labor, other and total with the freeze time; parts may stay null = not
-- available) and the total is the sum of its parts (parts count once they carry a cost)
ALTER TABLE app.work_order_closeout ADD CONSTRAINT ck_work_order_closeout_cost CHECK (
  (cost_frozen_at IS NULL AND labor_cost IS NULL AND parts_cost IS NULL AND other_cost IS NULL AND total_cost IS NULL AND rate_missing_count IS NULL AND NOT incomplete_cost)
  OR (cost_frozen_at IS NOT NULL AND labor_cost IS NOT NULL AND other_cost IS NOT NULL AND total_cost IS NOT NULL AND rate_missing_count IS NOT NULL
      AND total_cost = labor_cost + other_cost + coalesce(parts_cost, 0) AND (rate_missing_count = 0 OR incomplete_cost)));
ALTER TABLE app.work_order_closeout ADD CONSTRAINT fk_work_order_closeout_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.work_order_closeout ADD CONSTRAINT fk_work_order_closeout_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.work_order_closeout ADD CONSTRAINT fk_work_order_closeout_completed_by FOREIGN KEY (org_id, completed_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.work_order_closeout ADD CONSTRAINT fk_work_order_closeout_verifier_user_id FOREIGN KEY (org_id, verifier_user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.work_order_closeout ADD CONSTRAINT fk_work_order_closeout_returned_by FOREIGN KEY (org_id, returned_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.work_order_closeout ADD CONSTRAINT fk_work_order_closeout_remote_method_id FOREIGN KEY (org_id, remote_method_id) REFERENCES app.config_list_value (org_id, id);
-- a round names a signature OF ITSELF (subject_id = the round's id) on its own order; checked at commit (M038 item 4)
ALTER TABLE app.work_order_closeout ADD CONSTRAINT fk_work_order_closeout_completer_signature_id FOREIGN KEY (org_id, work_order_id, id, completer_signature_id)
  REFERENCES app.signature (org_id, work_order_id, subject_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE app.work_order_closeout ADD CONSTRAINT fk_work_order_closeout_verifier_signature_id FOREIGN KEY (org_id, work_order_id, id, verifier_signature_id)
  REFERENCES app.signature (org_id, work_order_id, subject_id, id) DEFERRABLE INITIALLY DEFERRED;
-- one live round per order (a returned or superseded round no longer counts)
CREATE UNIQUE INDEX ux_work_order_closeout_live ON app.work_order_closeout (org_id, work_order_id) WHERE state NOT IN ('returned','superseded');
CREATE INDEX ix_work_order_closeout_completed_by ON app.work_order_closeout (org_id, completed_by);
CREATE INDEX ix_work_order_closeout_verifier_user_id ON app.work_order_closeout (org_id, verifier_user_id) WHERE verifier_user_id IS NOT NULL;
CREATE INDEX ix_work_order_closeout_returned_by ON app.work_order_closeout (org_id, returned_by) WHERE returned_by IS NOT NULL;
CREATE INDEX ix_work_order_closeout_remote_method_id ON app.work_order_closeout (org_id, remote_method_id) WHERE remote_method_id IS NOT NULL;
CREATE INDEX ix_work_order_closeout_completer_signature_id ON app.work_order_closeout (org_id, completer_signature_id) WHERE completer_signature_id IS NOT NULL;
CREATE INDEX ix_work_order_closeout_verifier_signature_id ON app.work_order_closeout (org_id, verifier_signature_id) WHERE verifier_signature_id IS NOT NULL;
-- the "Awaiting verification" view of the work order list (F100)
CREATE INDEX ix_work_order_closeout_awaiting ON app.work_order_closeout (org_id, completed_recorded_at) WHERE state = 'awaiting_verification';
ALTER TABLE app.work_order_closeout ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.work_order_closeout FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.work_order_closeout AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.work_order_closeout FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.work_order_closeout TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.work_order_closeout FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.work_order_closeout FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.work_order_closeout FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
-- the completion content never changes (a correction of a closed order is an addendum, R6b)
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order_closeout FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'work_order_id', 'round_no', 'level', 'completed_by', 'completed_at', 'completed_recorded_at', 'late_entry', 'late_reason', 'finding',
  'what_was_done', 'completion_note', 'verification_reason', 'self_cert_reason', 'created_at', 'created_by');

-- spec 6.1: the state moves only along the table (WW001); a superseded round never changes (WW001); the signature,
-- verifier, remote, return and exception columns are written once (WW003); the cost snapshot changes only until it is
-- frozen (WW003); the mode changes only from separate_verifier to remote_on_call (WW003)
CREATE FUNCTION app.tg_work_order_closeout_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  once text[] := ARRAY['completer_signature_id','verifier_user_id','verifier_signature_id','verified_at','verified_recorded_at',
                       'remote_method_id','remote_at','return_reason','returned_by','returned_at','exception_kind','superseded_at'];
  cost text[] := ARRAY['labor_cost','parts_cost','other_cost','total_cost','currency','incomplete_cost','rate_missing_count','cost_frozen_at'];
  c text;
BEGIN
  IF OLD.state = 'superseded' THEN
    RAISE EXCEPTION 'closeout round % is superseded and cannot change', OLD.id USING ERRCODE = 'WW001';
  END IF;
  IF NEW.state IS DISTINCT FROM OLD.state AND NOT (
       (OLD.state = 'awaiting_verification' AND NEW.state IN ('verified','remote_verified','returned','superseded'))
       OR (OLD.state IN ('recorded','certified','verified','remote_verified','returned') AND NEW.state = 'superseded')) THEN
    RAISE EXCEPTION 'closeout round % cannot move from % to %', OLD.id, OLD.state, NEW.state USING ERRCODE = 'WW001';
  END IF;
  IF NEW.verification_mode IS DISTINCT FROM OLD.verification_mode
     AND NOT (OLD.verification_mode = 'separate_verifier' AND NEW.verification_mode = 'remote_on_call') THEN
    RAISE EXCEPTION 'the verification mode of closeout round % cannot change from % to %', OLD.id, OLD.verification_mode, NEW.verification_mode USING ERRCODE = 'WW003';
  END IF;
  FOREACH c IN ARRAY once LOOP
    IF to_jsonb(OLD) -> c <> 'null'::jsonb AND to_jsonb(NEW) -> c IS DISTINCT FROM to_jsonb(OLD) -> c THEN
      RAISE EXCEPTION 'column % of closeout round % is written once', c, OLD.id USING ERRCODE = 'WW003';
    END IF;
  END LOOP;
  IF OLD.cost_frozen_at IS NOT NULL THEN
    FOREACH c IN ARRAY cost LOOP
      IF to_jsonb(NEW) -> c IS DISTINCT FROM to_jsonb(OLD) -> c THEN
        RAISE EXCEPTION 'the cost snapshot of closeout round % is frozen (column %)', OLD.id, c USING ERRCODE = 'WW003';
      END IF;
    END LOOP;
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_work_order_closeout_frozen BEFORE UPDATE ON app.work_order_closeout
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_closeout_frozen();
-- sealed with the order: no round is added or changed once the order is closed (WW001); write the round before the close.
-- Named tg_a_... so it fires before tg_bump_row_version, tg_immutable_keys and tg_work_order_closeout_frozen (name order)
CREATE TRIGGER tg_a_work_order_child_sealed BEFORE INSERT OR UPDATE ON app.work_order_closeout
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_child_sealed();

-- ---------------------------------------------------------------- 3. work_order_asset: failure data (F97)
ALTER TABLE app.work_order_asset ADD COLUMN observed_failure_id uuid;
ALTER TABLE app.work_order_asset ADD COLUMN cause_id uuid;
ALTER TABLE app.work_order_asset ADD COLUMN mechanism_id uuid;
ALTER TABLE app.work_order_asset ADD COLUMN failed_component_id uuid;
ALTER TABLE app.work_order_asset ADD COLUMN how_detected_id uuid;
ALTER TABLE app.work_order_asset ADD COLUMN remedy_id uuid;
ALTER TABLE app.work_order_asset ADD COLUMN observed_failure_other_text text CHECK (observed_failure_other_text IS NULL OR char_length(btrim(observed_failure_other_text)) BETWEEN 1 AND 200);
ALTER TABLE app.work_order_asset ADD COLUMN cause_other_text text CHECK (cause_other_text IS NULL OR char_length(btrim(cause_other_text)) BETWEEN 1 AND 200);
ALTER TABLE app.work_order_asset ADD COLUMN mechanism_other_text text CHECK (mechanism_other_text IS NULL OR char_length(btrim(mechanism_other_text)) BETWEEN 1 AND 200);
ALTER TABLE app.work_order_asset ADD COLUMN failed_component_other_text text CHECK (failed_component_other_text IS NULL OR char_length(btrim(failed_component_other_text)) BETWEEN 1 AND 200);
ALTER TABLE app.work_order_asset ADD COLUMN how_detected_other_text text CHECK (how_detected_other_text IS NULL OR char_length(btrim(how_detected_other_text)) BETWEEN 1 AND 200);
ALTER TABLE app.work_order_asset ADD COLUMN remedy_other_text text CHECK (remedy_other_text IS NULL OR char_length(btrim(remedy_other_text)) BETWEEN 1 AND 200);
ALTER TABLE app.work_order_asset ADD CONSTRAINT fk_work_order_asset_observed_failure_id FOREIGN KEY (org_id, observed_failure_id) REFERENCES app.failure_code (org_id, id) NOT VALID;
ALTER TABLE app.work_order_asset ADD CONSTRAINT fk_work_order_asset_cause_id FOREIGN KEY (org_id, cause_id) REFERENCES app.failure_code (org_id, id) NOT VALID;
ALTER TABLE app.work_order_asset ADD CONSTRAINT fk_work_order_asset_mechanism_id FOREIGN KEY (org_id, mechanism_id) REFERENCES app.failure_code (org_id, id) NOT VALID;
ALTER TABLE app.work_order_asset ADD CONSTRAINT fk_work_order_asset_failed_component_id FOREIGN KEY (org_id, failed_component_id) REFERENCES app.failure_code (org_id, id) NOT VALID;
ALTER TABLE app.work_order_asset ADD CONSTRAINT fk_work_order_asset_how_detected_id FOREIGN KEY (org_id, how_detected_id) REFERENCES app.failure_code (org_id, id) NOT VALID;
ALTER TABLE app.work_order_asset ADD CONSTRAINT fk_work_order_asset_remedy_id FOREIGN KEY (org_id, remedy_id) REFERENCES app.failure_code (org_id, id) NOT VALID;
ALTER TABLE app.work_order_asset VALIDATE CONSTRAINT fk_work_order_asset_observed_failure_id;
ALTER TABLE app.work_order_asset VALIDATE CONSTRAINT fk_work_order_asset_cause_id;
ALTER TABLE app.work_order_asset VALIDATE CONSTRAINT fk_work_order_asset_mechanism_id;
ALTER TABLE app.work_order_asset VALIDATE CONSTRAINT fk_work_order_asset_failed_component_id;
ALTER TABLE app.work_order_asset VALIDATE CONSTRAINT fk_work_order_asset_how_detected_id;
ALTER TABLE app.work_order_asset VALIDATE CONSTRAINT fk_work_order_asset_remedy_id;
CREATE INDEX ix_work_order_asset_observed_failure_id ON app.work_order_asset (org_id, observed_failure_id) WHERE observed_failure_id IS NOT NULL;
CREATE INDEX ix_work_order_asset_cause_id ON app.work_order_asset (org_id, cause_id) WHERE cause_id IS NOT NULL;
CREATE INDEX ix_work_order_asset_mechanism_id ON app.work_order_asset (org_id, mechanism_id) WHERE mechanism_id IS NOT NULL;
CREATE INDEX ix_work_order_asset_failed_component_id ON app.work_order_asset (org_id, failed_component_id) WHERE failed_component_id IS NOT NULL;
CREATE INDEX ix_work_order_asset_how_detected_id ON app.work_order_asset (org_id, how_detected_id) WHERE how_detected_id IS NOT NULL;
CREATE INDEX ix_work_order_asset_remedy_id ON app.work_order_asset (org_id, remedy_id) WHERE remedy_id IS NOT NULL;

-- each failure column names a code of its own kind (observed_failure_id an observed_failure code, and so on); 23514
CREATE FUNCTION app.tg_work_order_asset_failure_kind() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  cols text[] := ARRAY['observed_failure','cause','mechanism','failed_component','how_detected','remedy'];
  k text;
  v uuid;
BEGIN
  FOREACH k IN ARRAY cols LOOP
    v := (to_jsonb(NEW) ->> (k || '_id'))::uuid;
    IF v IS NOT NULL AND (TG_OP = 'INSERT' OR v IS DISTINCT FROM (to_jsonb(OLD) ->> (k || '_id'))::uuid)
       AND NOT EXISTS (SELECT 1 FROM app.failure_code f WHERE f.org_id = NEW.org_id AND f.id = v AND f.kind = k) THEN
      RAISE EXCEPTION 'work order asset line %: %_id must name a failure code of kind %', NEW.id, k, k
        USING ERRCODE = '23514', CONSTRAINT = 'ck_work_order_asset_failure_kind';
    END IF;
  END LOOP;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_work_order_asset_failure_kind BEFORE INSERT OR UPDATE ON app.work_order_asset
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_asset_failure_kind();

-- ---------------------------------------------------------------- 4. work_order.sealed_regulated and the freeze (F91)
ALTER TABLE app.work_order ADD COLUMN sealed_regulated boolean;

-- the M030 function with one change: a closed order is judged "regulated" by its snapshot sealed_regulated when the close
-- wrote one, and by the M030 live rule (closeout level regulated_inspection or the type setting regulated) only when it
-- is null. The reopen columns and every other behaviour are as in M030.
CREATE OR REPLACE FUNCTION app.tg_work_order_closed_freeze() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  reopen_cols text[] := ARRAY['status','reopen_count','row_version','updated_at','updated_by'];
  regulated boolean;
BEGIN
  IF OLD.status <> 'closed' THEN
    RETURN NEW;
  END IF;
  IF OLD.sealed_regulated IS NOT NULL THEN
    regulated := OLD.sealed_regulated;
  ELSE
    regulated := OLD.closeout_level = 'regulated_inspection' OR EXISTS (
      SELECT 1 FROM app.work_order_type_setting s WHERE s.org_id = OLD.org_id AND s.type_value_id = OLD.type_id AND s.regulated);
  END IF;
  IF regulated THEN
    RAISE EXCEPTION 'a closed regulated work order cannot change; record an addendum' USING ERRCODE = 'WW001';
  END IF;
  IF NEW.status <> 'in_progress' OR NEW.reopen_count <> OLD.reopen_count + 1
     OR (to_jsonb(NEW) - reopen_cols) IS DISTINCT FROM (to_jsonb(OLD) - reopen_cols) THEN
    RAISE EXCEPTION 'a closed work order is sealed; only a reopen may change it (record an addendum otherwise)' USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;

-- ---------------------------------------------------------------- 5. work_order_status_event.implicit_start (F99)
ALTER TABLE app.work_order_status_event ADD COLUMN implicit_start boolean DEFAULT false NOT NULL;
ALTER TABLE app.work_order_status_event ADD CONSTRAINT ck_work_order_status_event_implicit_start CHECK (NOT implicit_start OR transition = 'start') NOT VALID;
ALTER TABLE app.work_order_status_event VALIDATE CONSTRAINT ck_work_order_status_event_implicit_start;

-- ---------------------------------------------------------------- 6. asset_status_event: an out-of-service episode names its order (F101)
ALTER TABLE app.asset_status_event DROP CONSTRAINT ck_asset_status_event_work_order;
ALTER TABLE app.asset_status_event ADD CONSTRAINT ck_asset_status_event_work_order CHECK ((coalesce(source, '') IN ('work_order','out_of_service')) = (work_order_id IS NOT NULL)) NOT VALID;
ALTER TABLE app.asset_status_event VALIDATE CONSTRAINT ck_asset_status_event_work_order;
