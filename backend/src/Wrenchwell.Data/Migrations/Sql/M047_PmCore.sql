-- M047 (Run 4 round R2, PM core: PMS-01, 02, 03, 07, 09, 13, 14, 15; Functional Spec Preventive Maintenance v1 sections 3, 4,
-- 4.1, 4.2, 4.3, 5.1, 6.1 to 6.4 and 13; Run 4 Architecture Addendum D1, D3, D5, D6, D10, D11, D12, D25). Additive only;
-- M001-M046 are not edited (M030 stays frozen: the work order changes are new statements here).
-- Every NEW table: composite primary key (org_id, id), UUIDv7 ids, every foreign key carries org_id (a row only ever
-- references rows of its own organization), RLS ENABLE + FORCE with ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE
-- grant, tg_bump_row_version, tg_reject_delete (WW002), tg_reject_truncate, tg_immutable_keys (id, org_id and the parent
-- keys), the common audit columns, an index on every foreign key. Nothing is deleted.
-- 1. app.numbering_sequence.applies_to gains 'pm_schedule' (the PM number, "PM-" + 6 digits; the sequence row is seeded by
--    the configuration baseline). numbering_sequence_applies_to_check dropped and re-added under the same name with every
--    earlier value kept (the M029 technique).
-- 2. app.pm_schedule (spec 4.1, 6.1; D1, D5, D6, D10, D11, D12): the PM definition. number unique per organization
--    (uq_pm_schedule_number) and immutable (WW003); name 3 to 200, unique among non-retired schedules of the organization,
--    case-insensitive (ux_pm_schedule_name_live, lower(name) WHERE state <> 'retired'); state draft, active, suspended or
--    retired; suspend_cause set exactly while suspended (ck_pm_schedule_suspend); suspend_reason_id (spec 4.1, list
--    "PM suspend reason"); kind; regulated / regulatory (regulatory implies regulated); the hard maximum value and unit
--    together, the earliest-allowed window value and unit together; a regulated PM carries hard max, source citation and
--    interval effective date (ck_pm_schedule_regulated), never consolidates (ck_pm_schedule_regulated_policy: open_order_policy
--    create_new) and always generates missed cycles immediately overdue (ck_pm_schedule_regulated_missed, D10: "regulated is
--    always immediate_overdue"). Job plan pin: checklist_template_id with checklist_template_version naming a real version of
--    THAT template (fk_pm_schedule_checklist_template_version to uq_checklist_template_version_no), work_order_template_id.
--    work_order_type_id and priority_id are configuration list values (required). lead_time_days 0..365 has NO database
--    default (rule data scheduling.pm.lead_time_default_days; the service writes it). season_months: smallint[] of months 1
--    to 12, no nulls, at least one. active_to >= active_from. parent_pm_schedule_id (PMS-08, R3) never itself. version >= 1
--    and never goes down. retired_at, retired_by and retire_reason are set exactly when retired (ck_pm_schedule_retired).
--    tg_a_pm_schedule_state (WW001): state moves only along spec 6.1 (draft -> active, draft -> retired, active <-> suspended,
--    active -> retired, suspended -> retired; same state for edits); a Retired schedule is frozen except row_version,
--    updated_at and updated_by.
-- 3. app.pm_schedule_version (spec 4.2, PMS-13): one immutable snapshot per version (unique per schedule,
--    uq_pm_schedule_version_version). The approver is never the proposer. APPEND-ONLY: ww_app SELECT and INSERT only;
--    tg_a_pm_schedule_version_frozen refuses every UPDATE for every role (WW001).
-- 4. app.pm_change_proposal (spec 6.4, PMS-13; D6): state proposed, approved, rejected or withdrawn; reason 1 to 1000;
--    current and proposed snapshots (jsonb objects); changed_attributes (at least one). ck_pm_change_proposal_decision:
--    proposed carries no decision; approved and rejected name the decider (rejected also a reason); withdrawn (by the
--    proposer) carries decided_at only. ck_pm_change_proposal_not_proposer: the decider is never the proposer. At most one
--    proposed row per schedule (ux_pm_change_proposal_open). tg_pm_change_proposal_frozen: the only UPDATE is the decision,
--    proposed -> approved, rejected or withdrawn, once (WW001 after it or for another move; WW003 for any other column).
-- 5. app.pm_trigger (spec 4.2, 5): kind calendar, meter or event; sequence >= 0; params a jsonb object (validated per kind
--    by the service); removal = active false + removed_at + removed_by (ck_pm_trigger_removed); never deleted.
-- 6. app.pm_target (spec 4.2; PMS-01, PMS-09): target_type asset, asset_class or location with exactly the matching
--    reference set (ck_pm_target_reference); site_id required; stop_checklist_template_id (routes, Inspections). One live
--    target per (schedule, type, reference, site) (ux_pm_target_live WHERE removed_at IS NULL); removal = removed_at +
--    removed_by. The schedule and the reference are immutable.
-- 7. app.pm_instance (spec 4.2, 6.2; D1): one per target asset (uq_pm_instance_asset (org_id, pm_schedule_id, asset_id));
--    state waiting, due_soon, generated, overdue, suspended or retired; counters >= 0; site_tz_id (the zone of the last
--    due computation). uq_pm_instance_schedule_id (org_id, pm_schedule_id, id) is the key a cycle names its instance by
--    (an instance of THAT schedule). The schedule and the asset are immutable.
-- 8. app.pm_cycle (spec 4.2, 6.3; D3, D10, D11): one row per instance per cycle. uq_pm_cycle_instance_key UNIQUE (org_id,
--    instance_id, cycle_key) is binding (D3): the R3 generator writes INSERT ... ON CONFLICT ON CONSTRAINT
--    uq_pm_cycle_instance_key DO NOTHING in the same transaction as the work order and the instance advance. outcome open,
--    completed, skipped, cancelled, consolidated, suppressed, missed or suspended_excluded; a completed cycle has its
--    completion instant and local date; generated_at and generated_local_date together; consolidated_into_cycle_id never
--    itself. regulated has no default (copied from the schedule by the generator). uq_pm_cycle_schedule_id (org_id,
--    pm_schedule_id, id) is the key a work order names its cycle by. Append-mostly: tg_a_pm_cycle_frozen refuses any change
--    once the outcome is final (not open) except row_version, updated_at and updated_by (WW001); instance_id,
--    pm_schedule_id, cycle_key, trigger_kind and regulated are immutable (WW003).
-- 9. app.work_order (REUSE, additive): fk_work_order_pm_schedule_id (org_id, pm_schedule_id) -> pm_schedule (NOT VALID, then
--    VALIDATE; M030 left the column without a key). New column pm_cycle_id with fk_work_order_pm_cycle_id (org_id,
--    pm_schedule_id, pm_cycle_id) -> pm_cycle (org_id, pm_schedule_id, id): the cycle belongs to the order's schedule.
--    ck_work_order_pm_cycle: a cycle needs the schedule. tg_immutable_keys re-created with pm_cycle_id added: the cycle is
--    set at INSERT only and never changes afterwards (WW003, null -> value included). The closed-order seal
--    (tg_work_order_closed_freeze) is unchanged and covers the new column (it compares the whole row).
-- The record types pm_schedule, pm_schedule_version, pm_change_proposal, pm_trigger, pm_target, pm_instance and pm_cycle
-- (never purged, D25 and spec 13) are registered by SystemSeeder.RegisterRecordTypesAsync (system-seed.json), not here.
-- Locks: work_order gets a nullable column (catalog only), two keys added NOT VALID and validated (SHARE UPDATE EXCLUSIVE)
-- and one CHECK validated the same way; numbering_sequence is a small table.

-- ---------------------------------------------------------------- 1. numbering sequence 'pm_schedule'
ALTER TABLE app.numbering_sequence DROP CONSTRAINT numbering_sequence_applies_to_check;
ALTER TABLE app.numbering_sequence ADD CONSTRAINT numbering_sequence_applies_to_check CHECK (applies_to IN (
  'asset_short_code','import_batch',
  'work_order','work_request',
  'pm_schedule'));

-- ---------------------------------------------------------------- 2. pm_schedule
CREATE TABLE app.pm_schedule (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  number text CHECK (char_length(number) BETWEEN 3 AND 20) NOT NULL,
  name text CHECK (char_length(btrim(name)) BETWEEN 3 AND 200) NOT NULL,
  description text CHECK (description IS NULL OR char_length(description) <= 4000),
  state text DEFAULT 'draft' CHECK (state IN ('draft','active','suspended','retired')) NOT NULL,
  suspend_cause text CHECK (suspend_cause IS NULL OR suspend_cause IN ('manual','asset_out_of_service','asset_retired','asset_transferred')),
  suspend_reason_id uuid,
  suspend_reason_text text CHECK (suspend_reason_text IS NULL OR char_length(suspend_reason_text) <= 500),
  suspend_until date,
  kind text DEFAULT 'maintenance' CHECK (kind IN ('maintenance','inspection_periodic','inspection_preuse','route')) NOT NULL,
  authority text CHECK (authority IS NULL OR char_length(authority) <= 500),
  requirement_text text CHECK (requirement_text IS NULL OR char_length(requirement_text) <= 4000),
  regulated boolean DEFAULT false NOT NULL,
  regulatory boolean DEFAULT false NOT NULL,
  hard_max_value integer CHECK (hard_max_value IS NULL OR hard_max_value > 0),
  hard_max_unit text CHECK (hard_max_unit IS NULL OR hard_max_unit IN ('days','weeks','months','years')),
  earliest_allowed_value integer CHECK (earliest_allowed_value IS NULL OR earliest_allowed_value > 0),
  earliest_allowed_unit text CHECK (earliest_allowed_unit IS NULL OR earliest_allowed_unit IN ('days','weeks','months','years')),
  source_citation text CHECK (source_citation IS NULL OR char_length(btrim(source_citation)) BETWEEN 1 AND 500),
  interval_effective_date date,
  hard_max_action text DEFAULT 'block' CHECK (hard_max_action IN ('block','warn')) NOT NULL,
  procedure_revision text CHECK (procedure_revision IS NULL OR char_length(btrim(procedure_revision)) BETWEEN 1 AND 100),
  checklist_template_id uuid,
  checklist_template_version integer CHECK (checklist_template_version IS NULL OR checklist_template_version >= 1),
  work_order_template_id uuid,
  work_order_type_id uuid NOT NULL,
  priority_id uuid NOT NULL,
  estimated_hours numeric(9,2) CHECK (estimated_hours IS NULL OR estimated_hours >= 0),
  assignee_team_id uuid,
  lead_time_days integer CHECK (lead_time_days BETWEEN 0 AND 365) NOT NULL,
  auto_approve text DEFAULT 'follow_type' CHECK (auto_approve IN ('follow_type','approve')) NOT NULL,
  mode_floating boolean DEFAULT false NOT NULL,
  early_completion_rule text CHECK (early_completion_rule IN ('from_previous_due','reset_from_completion')) NOT NULL,
  open_order_policy text DEFAULT 'create_new' CHECK (open_order_policy IN ('create_new','consolidate')) NOT NULL,
  season_months smallint[],
  active_from date,
  active_to date,
  missed_cycle_policy text DEFAULT 'latest_only' CHECK (missed_cycle_policy IN ('latest_only','immediate_overdue')) NOT NULL,
  parent_pm_schedule_id uuid,
  version integer DEFAULT 1 CHECK (version >= 1) NOT NULL,
  created_actor_kind text CHECK (created_actor_kind IS NULL OR created_actor_kind IN ('user','service_account','system_job','operator','ai','contact','rule')),
  import_batch_id uuid,
  activated_at timestamptz,
  retired_at timestamptz,
  retired_by uuid,
  retire_reason text CHECK (retire_reason IS NULL OR char_length(btrim(retire_reason)) BETWEEN 1 AND 1000),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.pm_schedule ADD CONSTRAINT pk_pm_schedule PRIMARY KEY (org_id, id);
ALTER TABLE app.pm_schedule ADD CONSTRAINT uq_pm_schedule_number UNIQUE (org_id, number);
-- a suspend cause exactly while suspended
ALTER TABLE app.pm_schedule ADD CONSTRAINT ck_pm_schedule_suspend CHECK ((state = 'suspended') = (suspend_cause IS NOT NULL));
-- regulatory implies regulated; value and unit come together
ALTER TABLE app.pm_schedule ADD CONSTRAINT ck_pm_schedule_regulatory CHECK (NOT regulatory OR regulated);
ALTER TABLE app.pm_schedule ADD CONSTRAINT ck_pm_schedule_hard_max CHECK ((hard_max_value IS NULL) = (hard_max_unit IS NULL));
ALTER TABLE app.pm_schedule ADD CONSTRAINT ck_pm_schedule_earliest_allowed CHECK ((earliest_allowed_value IS NULL) = (earliest_allowed_unit IS NULL));
-- PMS-03 / spec 4.1: a regulated PM names its hard maximum, its citation and the date the interval took effect
ALTER TABLE app.pm_schedule ADD CONSTRAINT ck_pm_schedule_regulated CHECK (
  NOT regulated OR (hard_max_value IS NOT NULL AND hard_max_unit IS NOT NULL AND source_citation IS NOT NULL AND interval_effective_date IS NOT NULL));
-- D10: regulated PMs are never consolidated and always generate a missed cycle immediately, overdue
ALTER TABLE app.pm_schedule ADD CONSTRAINT ck_pm_schedule_regulated_policy CHECK (NOT regulated OR open_order_policy = 'create_new');
ALTER TABLE app.pm_schedule ADD CONSTRAINT ck_pm_schedule_regulated_missed CHECK (NOT regulated OR missed_cycle_policy = 'immediate_overdue');
-- the pinned job plan version needs its template
ALTER TABLE app.pm_schedule ADD CONSTRAINT ck_pm_schedule_checklist_version CHECK (checklist_template_version IS NULL OR checklist_template_id IS NOT NULL);
ALTER TABLE app.pm_schedule ADD CONSTRAINT ck_pm_schedule_season_months CHECK (
  season_months IS NULL OR (cardinality(season_months) BETWEEN 1 AND 12 AND array_position(season_months, NULL) IS NULL
                            AND 1 <= ALL (season_months) AND 12 >= ALL (season_months)));
ALTER TABLE app.pm_schedule ADD CONSTRAINT ck_pm_schedule_active_window CHECK (active_to IS NULL OR active_from IS NULL OR active_to >= active_from);
ALTER TABLE app.pm_schedule ADD CONSTRAINT ck_pm_schedule_parent CHECK (parent_pm_schedule_id IS NULL OR parent_pm_schedule_id <> id);
-- retired exactly when the retirement is recorded (who, when, why)
ALTER TABLE app.pm_schedule ADD CONSTRAINT ck_pm_schedule_retired CHECK (
  (state = 'retired') = (retired_at IS NOT NULL) AND (retired_at IS NULL) = (retired_by IS NULL) AND (state = 'retired') = (retire_reason IS NOT NULL));
ALTER TABLE app.pm_schedule ADD CONSTRAINT fk_pm_schedule_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.pm_schedule ADD CONSTRAINT fk_pm_schedule_suspend_reason_id FOREIGN KEY (org_id, suspend_reason_id) REFERENCES app.config_list_value (org_id, id);
ALTER TABLE app.pm_schedule ADD CONSTRAINT fk_pm_schedule_checklist_template_id FOREIGN KEY (org_id, checklist_template_id) REFERENCES app.checklist_template (org_id, id);
ALTER TABLE app.pm_schedule ADD CONSTRAINT fk_pm_schedule_checklist_template_version FOREIGN KEY (org_id, checklist_template_id, checklist_template_version)
  REFERENCES app.checklist_template_version (org_id, template_id, version_no);
ALTER TABLE app.pm_schedule ADD CONSTRAINT fk_pm_schedule_work_order_template_id FOREIGN KEY (org_id, work_order_template_id) REFERENCES app.work_order_template (org_id, id);
ALTER TABLE app.pm_schedule ADD CONSTRAINT fk_pm_schedule_work_order_type_id FOREIGN KEY (org_id, work_order_type_id) REFERENCES app.config_list_value (org_id, id);
ALTER TABLE app.pm_schedule ADD CONSTRAINT fk_pm_schedule_priority_id FOREIGN KEY (org_id, priority_id) REFERENCES app.config_list_value (org_id, id);
ALTER TABLE app.pm_schedule ADD CONSTRAINT fk_pm_schedule_assignee_team_id FOREIGN KEY (org_id, assignee_team_id) REFERENCES app.team (org_id, id);
ALTER TABLE app.pm_schedule ADD CONSTRAINT fk_pm_schedule_parent_pm_schedule_id FOREIGN KEY (org_id, parent_pm_schedule_id) REFERENCES app.pm_schedule (org_id, id);
ALTER TABLE app.pm_schedule ADD CONSTRAINT fk_pm_schedule_retired_by FOREIGN KEY (org_id, retired_by) REFERENCES app.app_user (org_id, id);
-- unique among non-retired schedules, case-insensitive
CREATE UNIQUE INDEX ux_pm_schedule_name_live ON app.pm_schedule (org_id, lower(name)) WHERE state <> 'retired';
CREATE INDEX ix_pm_schedule_state ON app.pm_schedule (org_id, state);
CREATE INDEX ix_pm_schedule_suspend_reason_id ON app.pm_schedule (org_id, suspend_reason_id) WHERE suspend_reason_id IS NOT NULL;
CREATE INDEX ix_pm_schedule_checklist_template_id ON app.pm_schedule (org_id, checklist_template_id, checklist_template_version) WHERE checklist_template_id IS NOT NULL;
CREATE INDEX ix_pm_schedule_work_order_template_id ON app.pm_schedule (org_id, work_order_template_id) WHERE work_order_template_id IS NOT NULL;
CREATE INDEX ix_pm_schedule_work_order_type_id ON app.pm_schedule (org_id, work_order_type_id);
CREATE INDEX ix_pm_schedule_priority_id ON app.pm_schedule (org_id, priority_id);
CREATE INDEX ix_pm_schedule_assignee_team_id ON app.pm_schedule (org_id, assignee_team_id) WHERE assignee_team_id IS NOT NULL;
CREATE INDEX ix_pm_schedule_parent_pm_schedule_id ON app.pm_schedule (org_id, parent_pm_schedule_id) WHERE parent_pm_schedule_id IS NOT NULL;
CREATE INDEX ix_pm_schedule_retired_by ON app.pm_schedule (org_id, retired_by) WHERE retired_by IS NOT NULL;
ALTER TABLE app.pm_schedule ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.pm_schedule FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.pm_schedule AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.pm_schedule FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.pm_schedule TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.pm_schedule FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.pm_schedule FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.pm_schedule FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.pm_schedule FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('number', 'created_at', 'created_by');

-- spec 6.1: moves only along the state table; Retired is terminal and frozen except the row version bookkeeping; the
-- current version never goes down (WW001). Fires first (name order).
CREATE FUNCTION app.tg_pm_schedule_state() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep_cols text[] := ARRAY['row_version','updated_at','updated_by'];
BEGIN
  IF OLD.state = 'retired' THEN
    IF (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
      RAISE EXCEPTION 'PM schedule % is retired and cannot change', OLD.number USING ERRCODE = 'WW001';
    END IF;
    RETURN NEW;
  END IF;
  IF NEW.state <> OLD.state AND (OLD.state || '>' || NEW.state) NOT IN
       ('draft>active','draft>retired','active>suspended','suspended>active','active>retired','suspended>retired') THEN
    RAISE EXCEPTION 'PM schedule %: % to % is not a permitted transition', OLD.number, OLD.state, NEW.state USING ERRCODE = 'WW001';
  END IF;
  IF NEW.version < OLD.version THEN
    RAISE EXCEPTION 'PM schedule %: the version cannot go back from % to %', OLD.number, OLD.version, NEW.version USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_pm_schedule_state BEFORE UPDATE ON app.pm_schedule
  FOR EACH ROW EXECUTE FUNCTION app.tg_pm_schedule_state();

-- ---------------------------------------------------------------- 3. pm_schedule_version
CREATE TABLE app.pm_schedule_version (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  pm_schedule_id uuid NOT NULL,
  version integer CHECK (version >= 1) NOT NULL,
  effective_date date NOT NULL,
  snapshot jsonb CHECK (jsonb_typeof(snapshot) = 'object') NOT NULL,
  proposed_by uuid NOT NULL,
  approved_by uuid,
  approved_at timestamptz,
  reason text CHECK (reason IS NULL OR char_length(btrim(reason)) BETWEEN 1 AND 1000),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.pm_schedule_version ADD CONSTRAINT pk_pm_schedule_version PRIMARY KEY (org_id, id);
ALTER TABLE app.pm_schedule_version ADD CONSTRAINT uq_pm_schedule_version_version UNIQUE (org_id, pm_schedule_id, version);
-- approver and approval time together; separation of duties (the approver is never the proposer)
ALTER TABLE app.pm_schedule_version ADD CONSTRAINT ck_pm_schedule_version_approval CHECK (
  (approved_by IS NULL) = (approved_at IS NULL) AND (approved_by IS NULL OR approved_by <> proposed_by));
ALTER TABLE app.pm_schedule_version ADD CONSTRAINT fk_pm_schedule_version_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.pm_schedule_version ADD CONSTRAINT fk_pm_schedule_version_pm_schedule_id FOREIGN KEY (org_id, pm_schedule_id) REFERENCES app.pm_schedule (org_id, id);
ALTER TABLE app.pm_schedule_version ADD CONSTRAINT fk_pm_schedule_version_proposed_by FOREIGN KEY (org_id, proposed_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.pm_schedule_version ADD CONSTRAINT fk_pm_schedule_version_approved_by FOREIGN KEY (org_id, approved_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_pm_schedule_version_proposed_by ON app.pm_schedule_version (org_id, proposed_by);
CREATE INDEX ix_pm_schedule_version_approved_by ON app.pm_schedule_version (org_id, approved_by) WHERE approved_by IS NOT NULL;
ALTER TABLE app.pm_schedule_version ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.pm_schedule_version FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.pm_schedule_version AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.pm_schedule_version FROM PUBLIC;
GRANT SELECT, INSERT ON app.pm_schedule_version TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.pm_schedule_version FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.pm_schedule_version FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.pm_schedule_version FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.pm_schedule_version FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('pm_schedule_id', 'version');

-- PMS-13: a version is immutable; no UPDATE by any role (WW001). Fires first (name order).
CREATE FUNCTION app.tg_pm_schedule_version_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  RAISE EXCEPTION 'PM schedule version % is immutable (approve a new version)', OLD.id USING ERRCODE = 'WW001';
END $$;
CREATE TRIGGER tg_a_pm_schedule_version_frozen BEFORE UPDATE ON app.pm_schedule_version
  FOR EACH ROW EXECUTE FUNCTION app.tg_pm_schedule_version_frozen();

-- ---------------------------------------------------------------- 4. pm_change_proposal
CREATE TABLE app.pm_change_proposal (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  pm_schedule_id uuid NOT NULL,
  state text DEFAULT 'proposed' CHECK (state IN ('proposed','approved','rejected','withdrawn')) NOT NULL,
  base_version integer CHECK (base_version >= 1) NOT NULL,
  proposed_by uuid NOT NULL,
  proposed_at timestamptz DEFAULT now() NOT NULL,
  reason text CHECK (char_length(btrim(reason)) BETWEEN 1 AND 1000) NOT NULL,
  effective_date date,
  current_snapshot jsonb CHECK (jsonb_typeof(current_snapshot) = 'object') NOT NULL,
  proposed_snapshot jsonb CHECK (jsonb_typeof(proposed_snapshot) = 'object') NOT NULL,
  changed_attributes text[] CHECK (cardinality(changed_attributes) >= 1 AND array_position(changed_attributes, NULL) IS NULL) NOT NULL,
  decided_by uuid,
  decided_at timestamptz,
  decision_reason text CHECK (decision_reason IS NULL OR char_length(btrim(decision_reason)) BETWEEN 1 AND 1000),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.pm_change_proposal ADD CONSTRAINT pk_pm_change_proposal PRIMARY KEY (org_id, id);
-- proposed: no decision; approved / rejected: the decider and the time (rejected also a reason); withdrawn (by the proposer): the time only
ALTER TABLE app.pm_change_proposal ADD CONSTRAINT ck_pm_change_proposal_decision CHECK (
  (state IN ('approved','rejected')) = (decided_by IS NOT NULL)
  AND (state = 'proposed') = (decided_at IS NULL)
  AND (state <> 'rejected' OR decision_reason IS NOT NULL)
  AND (state <> 'proposed' OR decision_reason IS NULL));
ALTER TABLE app.pm_change_proposal ADD CONSTRAINT ck_pm_change_proposal_not_proposer CHECK (decided_by IS NULL OR decided_by <> proposed_by);
ALTER TABLE app.pm_change_proposal ADD CONSTRAINT fk_pm_change_proposal_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.pm_change_proposal ADD CONSTRAINT fk_pm_change_proposal_pm_schedule_id FOREIGN KEY (org_id, pm_schedule_id) REFERENCES app.pm_schedule (org_id, id);
ALTER TABLE app.pm_change_proposal ADD CONSTRAINT fk_pm_change_proposal_proposed_by FOREIGN KEY (org_id, proposed_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.pm_change_proposal ADD CONSTRAINT fk_pm_change_proposal_decided_by FOREIGN KEY (org_id, decided_by) REFERENCES app.app_user (org_id, id);
-- at most one open proposal per schedule
CREATE UNIQUE INDEX ux_pm_change_proposal_open ON app.pm_change_proposal (org_id, pm_schedule_id) WHERE state = 'proposed';
CREATE INDEX ix_pm_change_proposal_pm_schedule_id ON app.pm_change_proposal (org_id, pm_schedule_id, proposed_at);
CREATE INDEX ix_pm_change_proposal_state ON app.pm_change_proposal (org_id, state);
CREATE INDEX ix_pm_change_proposal_proposed_by ON app.pm_change_proposal (org_id, proposed_by);
CREATE INDEX ix_pm_change_proposal_decided_by ON app.pm_change_proposal (org_id, decided_by) WHERE decided_by IS NOT NULL;
ALTER TABLE app.pm_change_proposal ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.pm_change_proposal FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.pm_change_proposal AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.pm_change_proposal FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.pm_change_proposal TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.pm_change_proposal FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.pm_change_proposal FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.pm_change_proposal FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.pm_change_proposal FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('pm_schedule_id', 'proposed_by');

-- 6.4: the only change is the decision, proposed -> approved, rejected or withdrawn, once (WW001); nothing but the decision
-- columns changes (WW003)
CREATE FUNCTION app.tg_pm_change_proposal_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE decide_cols text[] := ARRAY['state','decided_by','decided_at','decision_reason','row_version','updated_at','updated_by'];
BEGIN
  IF OLD.state <> 'proposed' THEN
    RAISE EXCEPTION 'PM change proposal % is % and cannot change', OLD.id, OLD.state USING ERRCODE = 'WW001';
  END IF;
  IF NEW.state NOT IN ('approved','rejected','withdrawn') THEN
    RAISE EXCEPTION 'PM change proposal % can only be approved, rejected or withdrawn', OLD.id USING ERRCODE = 'WW001';
  END IF;
  IF (to_jsonb(NEW) - decide_cols) IS DISTINCT FROM (to_jsonb(OLD) - decide_cols) THEN
    RAISE EXCEPTION 'PM change proposal %: only the decision may be written', OLD.id USING ERRCODE = 'WW003';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_pm_change_proposal_frozen BEFORE UPDATE ON app.pm_change_proposal
  FOR EACH ROW EXECUTE FUNCTION app.tg_pm_change_proposal_frozen();

-- ---------------------------------------------------------------- 5. pm_trigger
CREATE TABLE app.pm_trigger (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  pm_schedule_id uuid NOT NULL,
  kind text CHECK (kind IN ('calendar','meter','event')) NOT NULL,
  sequence integer DEFAULT 0 CHECK (sequence >= 0) NOT NULL,
  params jsonb CHECK (jsonb_typeof(params) = 'object') NOT NULL,
  active boolean DEFAULT true NOT NULL,
  removed_at timestamptz,
  removed_by uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.pm_trigger ADD CONSTRAINT pk_pm_trigger PRIMARY KEY (org_id, id);
-- removal = active false + removed_at + removed_by (never deleted)
ALTER TABLE app.pm_trigger ADD CONSTRAINT ck_pm_trigger_removed CHECK ((removed_at IS NULL) = (removed_by IS NULL) AND (removed_at IS NULL OR NOT active));
ALTER TABLE app.pm_trigger ADD CONSTRAINT fk_pm_trigger_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.pm_trigger ADD CONSTRAINT fk_pm_trigger_pm_schedule_id FOREIGN KEY (org_id, pm_schedule_id) REFERENCES app.pm_schedule (org_id, id);
ALTER TABLE app.pm_trigger ADD CONSTRAINT fk_pm_trigger_removed_by FOREIGN KEY (org_id, removed_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_pm_trigger_pm_schedule_id ON app.pm_trigger (org_id, pm_schedule_id, sequence);
CREATE INDEX ix_pm_trigger_removed_by ON app.pm_trigger (org_id, removed_by) WHERE removed_by IS NOT NULL;
ALTER TABLE app.pm_trigger ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.pm_trigger FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.pm_trigger AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.pm_trigger FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.pm_trigger TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.pm_trigger FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.pm_trigger FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.pm_trigger FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.pm_trigger FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('pm_schedule_id', 'kind');

-- ---------------------------------------------------------------- 6. pm_target
CREATE TABLE app.pm_target (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  pm_schedule_id uuid NOT NULL,
  target_type text CHECK (target_type IN ('asset','asset_class','location')) NOT NULL,
  asset_id uuid,
  asset_class_id uuid,
  location_id uuid,
  site_id uuid NOT NULL,
  sequence integer DEFAULT 0 CHECK (sequence >= 0) NOT NULL,
  stop_checklist_template_id uuid,
  removed_at timestamptz,
  removed_by uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.pm_target ADD CONSTRAINT pk_pm_target PRIMARY KEY (org_id, id);
-- exactly the reference of the target type
ALTER TABLE app.pm_target ADD CONSTRAINT ck_pm_target_reference CHECK (
  (target_type = 'asset' AND asset_id IS NOT NULL AND asset_class_id IS NULL AND location_id IS NULL)
  OR (target_type = 'asset_class' AND asset_class_id IS NOT NULL AND asset_id IS NULL AND location_id IS NULL)
  OR (target_type = 'location' AND location_id IS NOT NULL AND asset_id IS NULL AND asset_class_id IS NULL));
ALTER TABLE app.pm_target ADD CONSTRAINT ck_pm_target_removed CHECK ((removed_at IS NULL) = (removed_by IS NULL));
ALTER TABLE app.pm_target ADD CONSTRAINT fk_pm_target_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.pm_target ADD CONSTRAINT fk_pm_target_pm_schedule_id FOREIGN KEY (org_id, pm_schedule_id) REFERENCES app.pm_schedule (org_id, id);
ALTER TABLE app.pm_target ADD CONSTRAINT fk_pm_target_asset_id FOREIGN KEY (org_id, asset_id) REFERENCES app.asset (org_id, id);
ALTER TABLE app.pm_target ADD CONSTRAINT fk_pm_target_asset_class_id FOREIGN KEY (org_id, asset_class_id) REFERENCES app.asset_class (org_id, id);
ALTER TABLE app.pm_target ADD CONSTRAINT fk_pm_target_location_id FOREIGN KEY (org_id, location_id) REFERENCES app.location_node (org_id, id);
ALTER TABLE app.pm_target ADD CONSTRAINT fk_pm_target_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.pm_target ADD CONSTRAINT fk_pm_target_stop_checklist_template_id FOREIGN KEY (org_id, stop_checklist_template_id) REFERENCES app.checklist_template (org_id, id);
ALTER TABLE app.pm_target ADD CONSTRAINT fk_pm_target_removed_by FOREIGN KEY (org_id, removed_by) REFERENCES app.app_user (org_id, id);
-- one live target per schedule, type, reference and site
CREATE UNIQUE INDEX ux_pm_target_live ON app.pm_target (org_id, pm_schedule_id, target_type, coalesce(asset_id, asset_class_id, location_id), site_id) WHERE removed_at IS NULL;
CREATE INDEX ix_pm_target_pm_schedule_id ON app.pm_target (org_id, pm_schedule_id, sequence);
CREATE INDEX ix_pm_target_asset_id ON app.pm_target (org_id, asset_id) WHERE asset_id IS NOT NULL;
CREATE INDEX ix_pm_target_asset_class_id ON app.pm_target (org_id, asset_class_id) WHERE asset_class_id IS NOT NULL;
CREATE INDEX ix_pm_target_location_id ON app.pm_target (org_id, location_id) WHERE location_id IS NOT NULL;
CREATE INDEX ix_pm_target_site_id ON app.pm_target (org_id, site_id);
CREATE INDEX ix_pm_target_stop_checklist_template_id ON app.pm_target (org_id, stop_checklist_template_id) WHERE stop_checklist_template_id IS NOT NULL;
CREATE INDEX ix_pm_target_removed_by ON app.pm_target (org_id, removed_by) WHERE removed_by IS NOT NULL;
ALTER TABLE app.pm_target ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.pm_target FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.pm_target AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.pm_target FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.pm_target TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.pm_target FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.pm_target FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.pm_target FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.pm_target FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'pm_schedule_id', 'target_type', 'asset_id', 'asset_class_id', 'location_id', 'site_id');

-- ---------------------------------------------------------------- 7. pm_instance
CREATE TABLE app.pm_instance (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  pm_schedule_id uuid NOT NULL,
  asset_id uuid NOT NULL,
  state text DEFAULT 'waiting' CHECK (state IN ('waiting','due_soon','generated','overdue','suspended','retired')) NOT NULL,
  last_completion_local_date date,
  last_completion_at timestamptz,
  last_completion_reading numeric,
  last_due_local_date date,
  next_due_local_date date,
  next_due_meter_value numeric,
  hard_max_due_local_date date,
  effective_due_local_date date,
  cycle_counter integer DEFAULT 0 CHECK (cycle_counter >= 0) NOT NULL,
  open_order_count integer DEFAULT 0 CHECK (open_order_count >= 0) NOT NULL,
  site_id uuid NOT NULL,
  site_tz_id text CHECK (char_length(site_tz_id) BETWEEN 1 AND 64) NOT NULL,
  activated_local_date date NOT NULL,
  rebased_at timestamptz,
  suspended_at timestamptz,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.pm_instance ADD CONSTRAINT pk_pm_instance PRIMARY KEY (org_id, id);
ALTER TABLE app.pm_instance ADD CONSTRAINT uq_pm_instance_asset UNIQUE (org_id, pm_schedule_id, asset_id);
-- the key a cycle names its instance by (an instance of THAT schedule)
ALTER TABLE app.pm_instance ADD CONSTRAINT uq_pm_instance_schedule_id UNIQUE (org_id, pm_schedule_id, id);
ALTER TABLE app.pm_instance ADD CONSTRAINT fk_pm_instance_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.pm_instance ADD CONSTRAINT fk_pm_instance_pm_schedule_id FOREIGN KEY (org_id, pm_schedule_id) REFERENCES app.pm_schedule (org_id, id);
ALTER TABLE app.pm_instance ADD CONSTRAINT fk_pm_instance_asset_id FOREIGN KEY (org_id, asset_id) REFERENCES app.asset (org_id, id);
ALTER TABLE app.pm_instance ADD CONSTRAINT fk_pm_instance_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
CREATE INDEX ix_pm_instance_asset_id ON app.pm_instance (org_id, asset_id);
CREATE INDEX ix_pm_instance_site_id ON app.pm_instance (org_id, site_id);
-- the generation sweep: live instances by effective due date
CREATE INDEX ix_pm_instance_due ON app.pm_instance (org_id, effective_due_local_date) WHERE state NOT IN ('suspended','retired');
ALTER TABLE app.pm_instance ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.pm_instance FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.pm_instance AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.pm_instance FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.pm_instance TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.pm_instance FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.pm_instance FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.pm_instance FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.pm_instance FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('pm_schedule_id', 'asset_id');

-- ---------------------------------------------------------------- 8. pm_cycle
CREATE TABLE app.pm_cycle (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  instance_id uuid NOT NULL,
  pm_schedule_id uuid NOT NULL,
  cycle_key text CHECK (char_length(cycle_key) BETWEEN 1 AND 80) NOT NULL,
  trigger_kind text CHECK (trigger_kind IN ('calendar','meter','event','hard_max','manual')) NOT NULL,
  fired_by uuid[] DEFAULT '{}' CHECK (array_position(fired_by, NULL) IS NULL) NOT NULL,
  due_local_date date NOT NULL,
  hard_max_local_date date,
  generated_at timestamptz,
  generated_local_date date,
  work_order_id uuid,
  completed_at timestamptz,
  completed_local_date date,
  outcome text DEFAULT 'open' CHECK (outcome IN ('open','completed','skipped','cancelled','consolidated','suppressed','missed','suspended_excluded')) NOT NULL,
  consolidated_into_cycle_id uuid,
  regulated boolean NOT NULL,
  planned_flag boolean DEFAULT true NOT NULL,
  frozen_flag boolean DEFAULT false NOT NULL,
  break_in_flag boolean DEFAULT false NOT NULL,
  finding_level text CHECK (finding_level IS NULL OR finding_level IN ('nothing','minor','major')),
  grace_days_applied integer CHECK (grace_days_applied IS NULL OR grace_days_applied >= 0),
  kpi_definition_version integer CHECK (kpi_definition_version IS NULL OR kpi_definition_version >= 1),
  site_tz_id text CHECK (char_length(site_tz_id) BETWEEN 1 AND 64) NOT NULL,
  reschedule_count integer DEFAULT 0 CHECK (reschedule_count >= 0) NOT NULL,
  late_days integer CHECK (late_days IS NULL OR late_days >= 0),
  source text DEFAULT 'sweep' CHECK (source IN ('sweep','manual','catch_up')) NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.pm_cycle ADD CONSTRAINT pk_pm_cycle PRIMARY KEY (org_id, id);
-- D3 (binding): one cycle per instance and cycle key; the generator's ON CONFLICT ON CONSTRAINT target
ALTER TABLE app.pm_cycle ADD CONSTRAINT uq_pm_cycle_instance_key UNIQUE (org_id, instance_id, cycle_key);
-- the key a work order names its cycle by (a cycle of the order's schedule)
ALTER TABLE app.pm_cycle ADD CONSTRAINT uq_pm_cycle_schedule_id UNIQUE (org_id, pm_schedule_id, id);
ALTER TABLE app.pm_cycle ADD CONSTRAINT ck_pm_cycle_generated CHECK ((generated_at IS NULL) = (generated_local_date IS NULL));
ALTER TABLE app.pm_cycle ADD CONSTRAINT ck_pm_cycle_completed CHECK (
  (completed_at IS NULL) = (completed_local_date IS NULL) AND (outcome <> 'completed' OR completed_at IS NOT NULL));
ALTER TABLE app.pm_cycle ADD CONSTRAINT ck_pm_cycle_consolidated CHECK (consolidated_into_cycle_id IS NULL OR consolidated_into_cycle_id <> id);
ALTER TABLE app.pm_cycle ADD CONSTRAINT fk_pm_cycle_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.pm_cycle ADD CONSTRAINT fk_pm_cycle_pm_schedule_id FOREIGN KEY (org_id, pm_schedule_id) REFERENCES app.pm_schedule (org_id, id);
ALTER TABLE app.pm_cycle ADD CONSTRAINT fk_pm_cycle_instance_id FOREIGN KEY (org_id, pm_schedule_id, instance_id) REFERENCES app.pm_instance (org_id, pm_schedule_id, id);
ALTER TABLE app.pm_cycle ADD CONSTRAINT fk_pm_cycle_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.pm_cycle ADD CONSTRAINT fk_pm_cycle_consolidated_into_cycle_id FOREIGN KEY (org_id, consolidated_into_cycle_id) REFERENCES app.pm_cycle (org_id, id);
CREATE INDEX ix_pm_cycle_instance_id ON app.pm_cycle (org_id, pm_schedule_id, instance_id);
CREATE INDEX ix_pm_cycle_work_order_id ON app.pm_cycle (org_id, work_order_id) WHERE work_order_id IS NOT NULL;
CREATE INDEX ix_pm_cycle_consolidated_into_cycle_id ON app.pm_cycle (org_id, consolidated_into_cycle_id) WHERE consolidated_into_cycle_id IS NOT NULL;
-- compliance and open-cycle reads by due date
CREATE INDEX ix_pm_cycle_due ON app.pm_cycle (org_id, due_local_date);
CREATE INDEX ix_pm_cycle_open ON app.pm_cycle (org_id, instance_id) WHERE outcome = 'open';
ALTER TABLE app.pm_cycle ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.pm_cycle FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.pm_cycle AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.pm_cycle FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.pm_cycle TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.pm_cycle FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.pm_cycle FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.pm_cycle FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.pm_cycle FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'instance_id', 'pm_schedule_id', 'cycle_key', 'trigger_kind', 'regulated');

-- 6.3: a final outcome freezes the row (compliance fact); only the row version bookkeeping may change (WW001). Fires first.
CREATE FUNCTION app.tg_pm_cycle_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep_cols text[] := ARRAY['row_version','updated_at','updated_by'];
BEGIN
  IF OLD.outcome <> 'open' AND (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
    RAISE EXCEPTION 'PM cycle % is % and cannot change', OLD.id, OLD.outcome USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_pm_cycle_frozen BEFORE UPDATE ON app.pm_cycle
  FOR EACH ROW EXECUTE FUNCTION app.tg_pm_cycle_frozen();

-- ---------------------------------------------------------------- 9. work_order: PM keys
ALTER TABLE app.work_order ADD CONSTRAINT fk_work_order_pm_schedule_id FOREIGN KEY (org_id, pm_schedule_id) REFERENCES app.pm_schedule (org_id, id) NOT VALID;
ALTER TABLE app.work_order VALIDATE CONSTRAINT fk_work_order_pm_schedule_id;
ALTER TABLE app.work_order ADD COLUMN pm_cycle_id uuid;
ALTER TABLE app.work_order ADD CONSTRAINT ck_work_order_pm_cycle CHECK (pm_cycle_id IS NULL OR pm_schedule_id IS NOT NULL) NOT VALID;
ALTER TABLE app.work_order VALIDATE CONSTRAINT ck_work_order_pm_cycle;
ALTER TABLE app.work_order ADD CONSTRAINT fk_work_order_pm_cycle_id FOREIGN KEY (org_id, pm_schedule_id, pm_cycle_id) REFERENCES app.pm_cycle (org_id, pm_schedule_id, id) NOT VALID;
ALTER TABLE app.work_order VALIDATE CONSTRAINT fk_work_order_pm_cycle_id;
CREATE INDEX ix_work_order_pm_cycle_id ON app.work_order (org_id, pm_cycle_id) WHERE pm_cycle_id IS NOT NULL;
-- the cycle is written at INSERT only and never changes afterwards (WW003)
DROP TRIGGER tg_immutable_keys ON app.work_order;
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'number', 'qr_code', 'source', 'work_order_template_id', 'pm_cycle_id', 'created_at', 'created_by');
