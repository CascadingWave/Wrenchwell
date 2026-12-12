-- M036 (Run 3 round R3b: WOM-09, WOM-11, WOM-34; Functional Spec Work Orders v1 sections 5, 6.2 and 6.3; R3b contract forks
-- F47, F48, F49 and the R3a carry-in "RS tenant isolation"). Additive only; M001-M035 are not edited.
-- Two tenant-owned tables, each with composite primary key (org_id, id), UUIDv7 ids, RLS ENABLE + FORCE with
-- ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE grant, tg_bump_row_version, tg_reject_delete (WW002),
-- tg_reject_truncate and tg_immutable_keys, the common audit columns, client_time and device_id. Every foreign key carries
-- org_id, so a row only ever references rows of its own organization.
-- 1. app.work_order_assignment (F47; spec 6.2): one assignee of a work order, a person (assignee_user_id) or a team
--    (assignee_team_id), exactly one (ck_work_order_assignment_assignee). state active, released or superseded; the
--    "inactive assignee" state of the spec is stored active with assignee_inactive_at set by the job (AS5, persons only).
--    origin assign (AS1, AS4), pick (AS2) or start (WO9: the starter takes an unassigned order); pick and start are always
--    a person. The pick race (AS2): ux_work_order_assignment_pick allows ONE active picked row per order (a row flagged
--    inactive by AS5 no longer counts, so the order can be picked again), so the second of two simultaneous picks fails
--    with 23505 (the service answers 409 wo_already_taken); one active row per order and
--    person (ux_work_order_assignment_active_user) and per order and team (ux_work_order_assignment_active_team).
--    warning_codes holds the qualification warning codes shown at assign or pick (WOM-11, D6: warnings never block);
--    warning_override_reason the reason given when proceeding with warnings (the override itself is recorded by
--    RecordOverrideAsync). A released or superseded row is history and never changes again
--    (tg_work_order_assignment_history, WW001); released and superseded carry their time and actor (CHECKs).
--    tg_work_order_child_sealed: no insert or update while the order is closed (WW001).
-- 2. app.work_order_type_setting.required_qualification_type_ids (F48; spec 5): uuid[] of qualification types required
--    by orders of the type, default empty, no null element, at most 50 (array elements carry no foreign key; the service
--    checks each id against app.qualification_type of the organization). A constant default: no table rewrite.
-- 3. app.work_order_approval (F49; spec 6.3): one approval round of a work order (round 1, 2, ... unique per order).
--    state pending, approved, declined, exempt_pending, exempt_approved, exempt_lapsed or superseded. Snapshots taken at
--    the request (type_required, threshold_snapshot, estimate_snapshot in USD; null = none) and the exemption window
--    (due_by, exempt states only) are immutable. One open round per order (ux_work_order_approval_open: pending,
--    exempt_pending or exempt_lapsed). AP7 opens round n + 1 naming previous_approval_id; the approved round keeps its
--    record. tg_work_order_approval_decided (WW001): a decided row (approved, declined, exempt_approved, superseded) never
--    changes again, and the state moves only along AP2, AP3, AP5, AP6 (pending -> approved | declined | superseded;
--    exempt_pending -> exempt_approved | exempt_lapsed | superseded; exempt_lapsed -> exempt_approved | superseded).
--    decided_by is the real person; decided_for_user_id the delegator whose approve right was used (delegation), else
--    null. A decline needs a reason (text or decline_reason_id from the Decline reason list). No seal trigger: an
--    after-the-fact approval of an emergency order may be given after the order is closed (spec 6.3, AP5 and AP6).
-- 4. platform.resolve_request_resend(p_code, p_email) (R3a carry-in): the "send me the link again" lookup carries no
--    tenant, so the reference code (display hyphen and case ignored) AND the contact email (trimmed, lower-cased) of the
--    same anonymous request resolve to (org_id, request_id); a spam request or an unverified contact gives no row, and
--    nothing says which part failed. SECURITY DEFINER owned by ww_owner, search_path pinned, EXECUTE to ww_app only (the
--    pattern of resolve_request_status, M033). The owner read policy ww_owner_resolve on app.request_contact is widened to
--    verified contacts (email_verified_at set) so the resolver sees a contact whatever its token columns hold.
-- Rule set workorders.approval (keys threshold_default_usd and after_fact_approval_hours, no value = none) and the
-- notification types are seeded by SystemSeeder from system-seed.json, not here.

-- ---------------------------------------------------------------- 1. work_order_assignment
CREATE TABLE app.work_order_assignment (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  work_order_id uuid NOT NULL,
  assignee_user_id uuid,
  assignee_team_id uuid,
  state text DEFAULT 'active' CHECK (state IN ('active','released','superseded')) NOT NULL,
  origin text DEFAULT 'assign' CHECK (origin IN ('assign','pick','start')) NOT NULL,
  assigned_by uuid NOT NULL,
  assigned_at timestamptz DEFAULT now() NOT NULL,
  assignee_inactive_at timestamptz,
  released_at timestamptz,
  released_by uuid,
  superseded_at timestamptz,
  superseded_by uuid,
  warning_codes text[] DEFAULT '{}'::text[] NOT NULL,
  warning_override_reason text CHECK (warning_override_reason IS NULL OR char_length(warning_override_reason) BETWEEN 1 AND 500),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100)
);
ALTER TABLE app.work_order_assignment ADD CONSTRAINT pk_work_order_assignment PRIMARY KEY (org_id, id);
ALTER TABLE app.work_order_assignment ADD CONSTRAINT ck_work_order_assignment_assignee CHECK (num_nonnulls(assignee_user_id, assignee_team_id) = 1);
ALTER TABLE app.work_order_assignment ADD CONSTRAINT ck_work_order_assignment_person_origin CHECK (origin = 'assign' OR assignee_user_id IS NOT NULL);
ALTER TABLE app.work_order_assignment ADD CONSTRAINT ck_work_order_assignment_inactive CHECK (assignee_inactive_at IS NULL OR assignee_user_id IS NOT NULL);
ALTER TABLE app.work_order_assignment ADD CONSTRAINT ck_work_order_assignment_released CHECK ((state = 'released') = (released_at IS NOT NULL) AND (released_at IS NULL) = (released_by IS NULL));
ALTER TABLE app.work_order_assignment ADD CONSTRAINT ck_work_order_assignment_superseded CHECK ((state = 'superseded') = (superseded_at IS NOT NULL) AND (superseded_at IS NULL) = (superseded_by IS NULL));
ALTER TABLE app.work_order_assignment ADD CONSTRAINT ck_work_order_assignment_warning_codes CHECK (cardinality(warning_codes) <= 20 AND array_position(warning_codes, NULL) IS NULL);
ALTER TABLE app.work_order_assignment ADD CONSTRAINT fk_work_order_assignment_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.work_order_assignment ADD CONSTRAINT fk_work_order_assignment_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.work_order_assignment ADD CONSTRAINT fk_work_order_assignment_assignee_user_id FOREIGN KEY (org_id, assignee_user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.work_order_assignment ADD CONSTRAINT fk_work_order_assignment_assignee_team_id FOREIGN KEY (org_id, assignee_team_id) REFERENCES app.team (org_id, id);
ALTER TABLE app.work_order_assignment ADD CONSTRAINT fk_work_order_assignment_assigned_by FOREIGN KEY (org_id, assigned_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.work_order_assignment ADD CONSTRAINT fk_work_order_assignment_released_by FOREIGN KEY (org_id, released_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.work_order_assignment ADD CONSTRAINT fk_work_order_assignment_superseded_by FOREIGN KEY (org_id, superseded_by) REFERENCES app.app_user (org_id, id);
-- AS2: one active picked row per order (the pick race); one active row per order and person, per order and team
CREATE UNIQUE INDEX ux_work_order_assignment_pick ON app.work_order_assignment (org_id, work_order_id) WHERE state = 'active' AND origin = 'pick' AND assignee_inactive_at IS NULL;
CREATE UNIQUE INDEX ux_work_order_assignment_active_user ON app.work_order_assignment (org_id, work_order_id, assignee_user_id) WHERE state = 'active' AND assignee_user_id IS NOT NULL;
CREATE UNIQUE INDEX ux_work_order_assignment_active_team ON app.work_order_assignment (org_id, work_order_id, assignee_team_id) WHERE state = 'active' AND assignee_team_id IS NOT NULL;
CREATE INDEX ix_work_order_assignment_work_order_id ON app.work_order_assignment (org_id, work_order_id, state);
CREATE INDEX ix_work_order_assignment_assignee_user_id ON app.work_order_assignment (org_id, assignee_user_id, state) WHERE assignee_user_id IS NOT NULL;
CREATE INDEX ix_work_order_assignment_assignee_team_id ON app.work_order_assignment (org_id, assignee_team_id, state) WHERE assignee_team_id IS NOT NULL;
CREATE INDEX ix_work_order_assignment_assigned_by ON app.work_order_assignment (org_id, assigned_by);
CREATE INDEX ix_work_order_assignment_released_by ON app.work_order_assignment (org_id, released_by) WHERE released_by IS NOT NULL;
CREATE INDEX ix_work_order_assignment_superseded_by ON app.work_order_assignment (org_id, superseded_by) WHERE superseded_by IS NOT NULL;
CREATE INDEX ix_work_order_assignment_inactive ON app.work_order_assignment (org_id, work_order_id) WHERE state = 'active' AND assignee_inactive_at IS NOT NULL;
ALTER TABLE app.work_order_assignment ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.work_order_assignment FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.work_order_assignment AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.work_order_assignment FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.work_order_assignment TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.work_order_assignment FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.work_order_assignment FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.work_order_assignment FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order_assignment FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('work_order_id', 'assignee_user_id', 'assignee_team_id', 'origin', 'assigned_by', 'assigned_at', 'warning_codes', 'warning_override_reason', 'created_at', 'created_by');
CREATE TRIGGER tg_work_order_child_sealed BEFORE INSERT OR UPDATE ON app.work_order_assignment
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_child_sealed();

-- spec 6.2: a released or superseded assignment is history (AS3, AS4 keep the old row); only an active row changes
CREATE FUNCTION app.tg_work_order_assignment_history() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.state <> 'active' THEN
    RAISE EXCEPTION 'work order assignment % is % and cannot change', OLD.id, OLD.state USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_work_order_assignment_history BEFORE UPDATE ON app.work_order_assignment
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_assignment_history();

-- ---------------------------------------------------------------- 2. work_order_type_setting.required_qualification_type_ids
ALTER TABLE app.work_order_type_setting ADD COLUMN required_qualification_type_ids uuid[] DEFAULT '{}'::uuid[] NOT NULL;
ALTER TABLE app.work_order_type_setting ADD CONSTRAINT ck_work_order_type_setting_qualifications
  CHECK (cardinality(required_qualification_type_ids) <= 50 AND array_position(required_qualification_type_ids, NULL) IS NULL);

-- ---------------------------------------------------------------- 3. work_order_approval
CREATE TABLE app.work_order_approval (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  work_order_id uuid NOT NULL,
  round integer DEFAULT 1 CHECK (round >= 1) NOT NULL,
  state text DEFAULT 'pending' CHECK (state IN ('pending','approved','declined','exempt_pending','exempt_approved','exempt_lapsed','superseded')) NOT NULL,
  type_required boolean DEFAULT false NOT NULL,
  threshold_snapshot numeric(14,2) CHECK (threshold_snapshot IS NULL OR threshold_snapshot >= 0),
  estimate_snapshot numeric(14,2) CHECK (estimate_snapshot IS NULL OR estimate_snapshot >= 0),
  previous_approval_id uuid,
  requested_at timestamptz DEFAULT now() NOT NULL,
  due_by timestamptz,
  decided_by uuid,
  decided_for_user_id uuid,
  decided_at timestamptz,
  decline_reason_id uuid,
  reason text CHECK (reason IS NULL OR char_length(reason) BETWEEN 1 AND 1000),
  lapsed_at timestamptz,
  superseded_at timestamptz,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100)
);
ALTER TABLE app.work_order_approval ADD CONSTRAINT pk_work_order_approval PRIMARY KEY (org_id, id);
ALTER TABLE app.work_order_approval ADD CONSTRAINT uq_work_order_approval_round UNIQUE (org_id, work_order_id, round);
ALTER TABLE app.work_order_approval ADD CONSTRAINT ck_work_order_approval_exempt CHECK ((state IN ('exempt_pending','exempt_approved','exempt_lapsed')) = (due_by IS NOT NULL));
ALTER TABLE app.work_order_approval ADD CONSTRAINT ck_work_order_approval_decided CHECK ((state IN ('approved','declined','exempt_approved')) = (decided_at IS NOT NULL) AND (decided_at IS NULL) = (decided_by IS NULL));
ALTER TABLE app.work_order_approval ADD CONSTRAINT ck_work_order_approval_delegator CHECK (decided_for_user_id IS NULL OR (decided_by IS NOT NULL AND decided_for_user_id <> decided_by));
ALTER TABLE app.work_order_approval ADD CONSTRAINT ck_work_order_approval_decline_reason CHECK (state <> 'declined' OR reason IS NOT NULL OR decline_reason_id IS NOT NULL);
ALTER TABLE app.work_order_approval ADD CONSTRAINT ck_work_order_approval_decline_only CHECK (decline_reason_id IS NULL OR state = 'declined');
ALTER TABLE app.work_order_approval ADD CONSTRAINT ck_work_order_approval_lapsed CHECK ((lapsed_at IS NULL OR state IN ('exempt_lapsed','exempt_approved','superseded')) AND (state <> 'exempt_lapsed' OR lapsed_at IS NOT NULL));
ALTER TABLE app.work_order_approval ADD CONSTRAINT ck_work_order_approval_superseded CHECK ((state = 'superseded') = (superseded_at IS NOT NULL));
ALTER TABLE app.work_order_approval ADD CONSTRAINT ck_work_order_approval_previous CHECK ((round = 1) = (previous_approval_id IS NULL) AND previous_approval_id IS DISTINCT FROM id);
ALTER TABLE app.work_order_approval ADD CONSTRAINT fk_work_order_approval_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.work_order_approval ADD CONSTRAINT fk_work_order_approval_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.work_order_approval ADD CONSTRAINT fk_work_order_approval_previous_approval_id FOREIGN KEY (org_id, previous_approval_id) REFERENCES app.work_order_approval (org_id, id);
ALTER TABLE app.work_order_approval ADD CONSTRAINT fk_work_order_approval_decided_by FOREIGN KEY (org_id, decided_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.work_order_approval ADD CONSTRAINT fk_work_order_approval_decided_for_user_id FOREIGN KEY (org_id, decided_for_user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.work_order_approval ADD CONSTRAINT fk_work_order_approval_decline_reason_id FOREIGN KEY (org_id, decline_reason_id) REFERENCES app.config_list_value (org_id, id);
-- one open round per order (AP1, AP4, AP7)
CREATE UNIQUE INDEX ux_work_order_approval_open ON app.work_order_approval (org_id, work_order_id) WHERE state IN ('pending','exempt_pending','exempt_lapsed');
CREATE INDEX ix_work_order_approval_state ON app.work_order_approval (org_id, state, requested_at);
CREATE INDEX ix_work_order_approval_due ON app.work_order_approval (org_id, due_by) WHERE state = 'exempt_pending';
CREATE INDEX ix_work_order_approval_previous_approval_id ON app.work_order_approval (org_id, previous_approval_id) WHERE previous_approval_id IS NOT NULL;
CREATE INDEX ix_work_order_approval_decided_by ON app.work_order_approval (org_id, decided_by) WHERE decided_by IS NOT NULL;
CREATE INDEX ix_work_order_approval_decided_for_user_id ON app.work_order_approval (org_id, decided_for_user_id) WHERE decided_for_user_id IS NOT NULL;
CREATE INDEX ix_work_order_approval_decline_reason_id ON app.work_order_approval (org_id, decline_reason_id) WHERE decline_reason_id IS NOT NULL;
ALTER TABLE app.work_order_approval ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.work_order_approval FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.work_order_approval AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.work_order_approval FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.work_order_approval TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.work_order_approval FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.work_order_approval FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.work_order_approval FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order_approval FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('work_order_id', 'round', 'type_required', 'threshold_snapshot', 'estimate_snapshot', 'previous_approval_id', 'requested_at', 'due_by', 'created_at', 'created_by');

-- spec 6.3: a decided approval is a record and never changes; the state moves only along AP2, AP3, AP5, AP6 (and to
-- superseded while open)
CREATE FUNCTION app.tg_work_order_approval_decided() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.state IN ('approved','declined','exempt_approved','superseded') THEN
    RAISE EXCEPTION 'work order approval % is % and cannot change', OLD.id, OLD.state USING ERRCODE = 'WW001';
  END IF;
  IF NEW.state <> OLD.state AND NOT (
       (OLD.state = 'pending' AND NEW.state IN ('approved','declined','superseded'))
    OR (OLD.state = 'exempt_pending' AND NEW.state IN ('exempt_approved','exempt_lapsed','superseded'))
    OR (OLD.state = 'exempt_lapsed' AND NEW.state IN ('exempt_approved','superseded'))) THEN
    RAISE EXCEPTION 'work order approval % cannot move from % to %', OLD.id, OLD.state, NEW.state USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_work_order_approval_decided BEFORE UPDATE ON app.work_order_approval
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_approval_decided();

-- ---------------------------------------------------------------- 4. platform.resolve_request_resend
-- the owner reads a verified contact as well (the resend needs no token); ww_owner is used only by the SECURITY DEFINER resolvers
ALTER POLICY ww_owner_resolve ON app.request_contact
  USING (confirm_token_hash IS NOT NULL OR status_token_hash IS NOT NULL OR email_verified_at IS NOT NULL);

-- "send me the link again": the reference code (display hyphen and case ignored) AND the verified contact email (trimmed,
-- lower-cased) of the same anonymous request that is not spam -> (org_id, request_id); otherwise no row. Codes are unique
-- per organization only, so the same address with the same code in two organizations returns a row for each.
CREATE FUNCTION platform.resolve_request_resend(p_code text, p_email text) RETURNS TABLE (org_id uuid, request_id uuid)
  LANGUAGE sql STABLE STRICT SECURITY DEFINER SET search_path = pg_catalog, app AS $$
  SELECT r.org_id, r.id
  FROM app.request_contact c
  JOIN app.work_request r ON r.org_id = c.org_id AND r.id = c.request_id AND r.contact_id = c.id
  WHERE r.reference_code = upper(replace(btrim(p_code), '-', ''))
    AND c.contact_email = lower(btrim(p_email))
    AND c.email_verified_at IS NOT NULL
    AND r.status <> 'spam'
  ORDER BY r.org_id, r.id
$$;
REVOKE ALL ON FUNCTION platform.resolve_request_resend(text, text) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION platform.resolve_request_resend(text, text) TO ww_app;
