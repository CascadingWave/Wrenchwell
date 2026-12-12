-- M056 (Run 4 round R8, projects: WOM-61, WOM-62, WOM-63; Functional Spec Projects v1 sections 4, 5, 6, 8, 9 and 13 (where
-- the spec says "M053" it means this migration); Addendum D23, D24, D25; Developer fork K147, which overrides the spec where it
-- is more specific: the project code is "PRJ-" + 4 digits, and a work order and its parent must not be in different projects
-- (refused, WOM-61-AC2; the spec's E8 "warning, not a block" is superseded). Additive only; M001-M055 are not edited (the
-- numbering CHECK is dropped and re-added under the same name with every earlier value kept; no earlier function or trigger
-- of app.work_order is edited or re-created). Nothing is deleted.
-- The NEW table: composite primary key (org_id, id), UUIDv7 id (the client id of an idempotent create, spec 3.6), every
-- foreign key carries org_id, RLS ENABLE + FORCE with ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE grant
-- (tg_reject_delete, WW002), tg_bump_row_version, tg_reject_truncate, tg_immutable_keys('code','created_at','created_by'), the
-- common audit columns, an index on every foreign key. An online-only planning surface (the M046 / M055 precedent): no
-- client_time or device_id. Retained, never purged (record type project, purge not supported, D25 conservative lean).
-- 1. app.numbering_sequence.applies_to gains 'project' (the project code, default "PRJ-" + 4 digits, never reused; the
--    sequence row is seeded by the configuration baseline, not here).
-- 2. app.project (spec 5.1): code unique per organization, immutable (WW003); name 3 to 120, unique among the
--    organization's non-cancelled projects ignoring case (ux_project_name_live, 23505); description up to 2000;
--    owner_user_id a user of the organization (active and holding projects.view at a site is the service's check);
--    site_ids at least one, no null, no duplicate (ck_project_sites, 23514), each a site of the organization (23503,
--    labelled fk_project_site_ids); planned_start / planned_end local dates, end not before start; planned_budget_cost
--    (USD, >= 0) and planned_hours (>= 0) optional; budget_ref free text 1 to 60 (no budget link until RPT-27).
--    state draft | active | on_hold | closed | cancelled (tg_a_project_state, WW001; spec 6.1): inserted draft; draft >
--    active (PJ3) | cancelled (PJ7); active > on_hold (PJ4) | closed (PJ6) | cancelled (PJ7); on_hold > active (PJ5) |
--    closed (PJ6) | cancelled (PJ7). Closed and cancelled are terminal and content-frozen (no reopen, no Draft > Closed).
--    activated_at is set by the first activation (Draft > Active) and never changes afterwards (a resume keeps it);
--    hold_reason (1 to 200) is written by a hold, required while On hold, kept after a resume and changes only on a hold;
--    cancel_reason (1 to 200) exactly when cancelled; closed_at, closed_by and open_orders_at_close (the count of
--    non-terminal member orders at close, >= 0, the WOM-63 warning evidence) exactly when closed. A site may leave site_ids
--    only while no member order sits at it (ck_project_sites_members, WW001; spec PJ2 / E17).
--    Nothing is stored about roll-ups or progress (D23, K148, K149: computed at read time).
-- 3. app.work_order (REUSE; spec 5.2): project_id uuid null (fk_work_order_project_id -> project, same organization; one
--    project per order); NOT in tg_immutable_keys (membership changes: link, unlink, move = unlink then link). The existing
--    tg_work_order_closed_freeze (whole-row compare, fires first by name) refuses a link or unlink on a Closed or imported
--    order. tg_work_order_project (BEFORE INSERT OR UPDATE OF project_id, parent_work_order_id; WW001) is the database floor
--    of MB1 / MB2 and K147, each refusal labelled with a constraint name the service maps:
--      ck_work_order_project_order_state  the order is Cancelled, Declined, Closed or imported (terminal; spec 5.2, E7)
--      ck_work_order_project_state        joining a project that is not Draft or Active (On hold, Closed, Cancelled block
--                                         new members, PJ4 / PJ6 / PJ7 / E11), or leaving a Closed or Cancelled project (MB2)
--      ck_work_order_project_site         the order's site is not in the project's site_ids (MB1, E6)
--      ck_work_order_project_parent       K147 / WOM-61-AC2: the order's parent is in a different project, or (on a link of
--                                         a parent) one of its children is; "different" means both in a project and the
--                                         projects differ (an order outside any project never blocks). The service maps it
--                                         to 422 cross_project_parent.
--    The project row and the parent order row are read FOR SHARE, so a close, hold, site change or a parent's move committing
--    at the same moment is serialized with the link. The site of a member order changing later is not refused here (the
--    service's rule; spec 5.2 limits membership at link time).
-- Not here, by design: the projects permission area (view, create, edit, administer) is already in system-seed.json,
-- AccessContracts (Areas.Projects, AreaActions), TenantProvisioning (AllAreas, Definitions, UpgradeAreas) since Run 4 R1a;
-- platform.permission.area has no value CHECK and 'administer' is in permission_action_check since M002: no SQL change. The
-- record type project (retained, purge false) is seeded by SystemSeeder (system-seed.json); the numbering row by
-- ConfigBaseline (baseline-config.json). Audit events (spec 9) go through IAuditWriter; no table here.
-- Locks: numbering_sequence is small (catalog change and one CHECK). work_order grows: one nullable column (catalog only, no
-- rewrite), the key added NOT VALID and then validated (SHARE UPDATE EXCLUSIVE during the scan, writes continue; flagged: one
-- scan of app.work_order), one partial index over no rows (SHARE lock for the build; the column is null on every existing
-- row) and one new trigger (brief SHARE ROW EXCLUSIVE, no scan). The new table is empty.

-- ---------------------------------------------------------------- 1. numbering sequence 'project'
ALTER TABLE app.numbering_sequence DROP CONSTRAINT numbering_sequence_applies_to_check;
ALTER TABLE app.numbering_sequence ADD CONSTRAINT numbering_sequence_applies_to_check CHECK (applies_to IN (
  'asset_short_code','import_batch',
  'work_order','work_request',
  'pm_schedule',
  'inspection_instance',
  'automation_rule',
  'project'));

-- ---------------------------------------------------------------- 2. project
CREATE TABLE app.project (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  code text CHECK (char_length(code) BETWEEN 1 AND 30) NOT NULL,
  name text CHECK (char_length(btrim(name)) BETWEEN 3 AND 120) NOT NULL,
  description text CHECK (description IS NULL OR char_length(description) BETWEEN 1 AND 2000),
  owner_user_id uuid NOT NULL,
  site_ids uuid[] NOT NULL,
  planned_start date,
  planned_end date,
  planned_budget_cost numeric(14,2) CHECK (planned_budget_cost IS NULL OR planned_budget_cost >= 0),
  planned_hours numeric(10,2) CHECK (planned_hours IS NULL OR planned_hours >= 0),
  budget_ref text CHECK (budget_ref IS NULL OR char_length(btrim(budget_ref)) BETWEEN 1 AND 60),
  state text DEFAULT 'draft' CHECK (state IN ('draft','active','on_hold','closed','cancelled')) NOT NULL,
  hold_reason text CHECK (hold_reason IS NULL OR char_length(btrim(hold_reason)) BETWEEN 1 AND 200),
  cancel_reason text CHECK (cancel_reason IS NULL OR char_length(btrim(cancel_reason)) BETWEEN 1 AND 200),
  activated_at timestamptz,
  closed_at timestamptz,
  closed_by uuid,
  open_orders_at_close integer CHECK (open_orders_at_close IS NULL OR open_orders_at_close >= 0),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.project ADD CONSTRAINT pk_project PRIMARY KEY (org_id, id);
-- the project code (PRJ-0007) is unique per organization and never reused
ALTER TABLE app.project ADD CONSTRAINT uq_project_code UNIQUE (org_id, code);
-- at least one site, no null element (duplicates and foreign sites: tg_a_project_state)
ALTER TABLE app.project ADD CONSTRAINT ck_project_sites CHECK (cardinality(site_ids) >= 1 AND array_position(site_ids, NULL) IS NULL);
ALTER TABLE app.project ADD CONSTRAINT ck_project_planned_dates CHECK (planned_start IS NULL OR planned_end IS NULL OR planned_end >= planned_start);
-- an On hold project has its hold reason (kept after a resume)
ALTER TABLE app.project ADD CONSTRAINT ck_project_hold CHECK (state <> 'on_hold' OR hold_reason IS NOT NULL);
-- cancelled exactly with its reason
ALTER TABLE app.project ADD CONSTRAINT ck_project_cancelled CHECK ((state = 'cancelled') = (cancel_reason IS NOT NULL));
-- a draft was never activated; an active, held or closed project was (a cancelled one may or may not have been)
ALTER TABLE app.project ADD CONSTRAINT ck_project_activated CHECK (
  (state <> 'draft' OR activated_at IS NULL) AND (state NOT IN ('active','on_hold','closed') OR activated_at IS NOT NULL));
-- closed exactly when the close is recorded: when, who and the open member count
ALTER TABLE app.project ADD CONSTRAINT ck_project_closed CHECK (
  (state = 'closed') = (closed_at IS NOT NULL) AND (closed_at IS NULL) = (closed_by IS NULL)
  AND (closed_at IS NULL) = (open_orders_at_close IS NULL));
ALTER TABLE app.project ADD CONSTRAINT fk_project_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.project ADD CONSTRAINT fk_project_owner_user_id FOREIGN KEY (org_id, owner_user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.project ADD CONSTRAINT fk_project_closed_by FOREIGN KEY (org_id, closed_by) REFERENCES app.app_user (org_id, id);
-- the name is unique among the organization's non-cancelled projects, ignoring case (a cancelled project frees its name)
CREATE UNIQUE INDEX ux_project_name_live ON app.project (org_id, lower(btrim(name))) WHERE state <> 'cancelled';
CREATE INDEX ix_project_state ON app.project (org_id, state);
CREATE INDEX ix_project_owner_user_id ON app.project (org_id, owner_user_id);
CREATE INDEX ix_project_closed_by ON app.project (org_id, closed_by) WHERE closed_by IS NOT NULL;
-- the list's site filter and the site-scope read (site_ids && the viewer's sites); RLS adds the organization
CREATE INDEX ix_project_site_ids ON app.project USING gin (site_ids);
ALTER TABLE app.project ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.project FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.project AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.project FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.project TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.project FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.project FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.project FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.project FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'code', 'created_at', 'created_by');

-- spec 6.1 as amended by K147 (WW001; the service answers 409). Fires first (name order: tg_a_ < tg_bump_ < tg_immutable_).
CREATE FUNCTION app.tg_project_state() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep_cols text[] := ARRAY['row_version','updated_at','updated_by'];
BEGIN
  IF TG_OP = 'INSERT' THEN
    IF NEW.state <> 'draft' THEN
      RAISE EXCEPTION 'project %: a new project is saved as Draft, not %', NEW.code, NEW.state USING ERRCODE = 'WW001';
    END IF;
    IF NEW.hold_reason IS NOT NULL THEN
      RAISE EXCEPTION 'project %: a new project has no hold reason', NEW.code USING ERRCODE = 'WW001';
    END IF;
  ELSE
    IF OLD.state IN ('closed','cancelled') THEN
      IF (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
        RAISE EXCEPTION 'project % is % and cannot change (create a new project instead)', OLD.code, OLD.state USING ERRCODE = 'WW001';
      END IF;
      RETURN NEW;
    END IF;
    IF NEW.state <> OLD.state AND (OLD.state || '>' || NEW.state) NOT IN
       ('draft>active','draft>cancelled','active>on_hold','active>closed','active>cancelled',
        'on_hold>active','on_hold>closed','on_hold>cancelled') THEN
      RAISE EXCEPTION 'project %: % to % is not a permitted transition', OLD.code, OLD.state, NEW.state USING ERRCODE = 'WW001';
    END IF;
    -- the first activation records when; nothing else touches it
    IF NEW.activated_at IS DISTINCT FROM OLD.activated_at AND NOT (OLD.state = 'draft' AND NEW.state = 'active') THEN
      RAISE EXCEPTION 'project %: the activation time is written by the first activation only', OLD.code USING ERRCODE = 'WW001';
    END IF;
    -- a hold writes its reason; nothing else touches it
    IF NEW.hold_reason IS DISTINCT FROM OLD.hold_reason AND NOT (OLD.state = 'active' AND NEW.state = 'on_hold') THEN
      RAISE EXCEPTION 'project %: the hold reason is written by a hold only', OLD.code USING ERRCODE = 'WW001';
    END IF;
  END IF;
  IF TG_OP = 'INSERT' OR NEW.site_ids IS DISTINCT FROM OLD.site_ids THEN
    IF cardinality(NEW.site_ids) <> (SELECT count(DISTINCT s) FROM unnest(NEW.site_ids) s) THEN
      RAISE EXCEPTION 'project %: a site is listed twice', NEW.code USING ERRCODE = '23514', CONSTRAINT = 'ck_project_sites';
    END IF;
    -- (R8 build: only within the row's own organization context; a row aimed at another organization is left to the RLS WITH CHECK, 42501)
    IF NEW.org_id IS NOT DISTINCT FROM coalesce(NULLIF(current_setting('app.org_id', true), '')::uuid, NEW.org_id)
       AND EXISTS (SELECT 1 FROM unnest(NEW.site_ids) s WHERE NOT EXISTS (SELECT 1 FROM app.site t WHERE t.org_id = NEW.org_id AND t.id = s)) THEN
      RAISE EXCEPTION 'project %: a site of the project is not a site of the organization', NEW.code USING ERRCODE = '23503', CONSTRAINT = 'fk_project_site_ids';
    END IF;
    -- spec PJ2 / E17: a site leaves the project only while no member order sits there
    IF TG_OP = 'UPDATE' AND EXISTS (SELECT 1 FROM app.work_order w
                                    WHERE w.org_id = NEW.org_id AND w.project_id = NEW.id AND NOT (w.site_id = ANY (NEW.site_ids))) THEN
      RAISE EXCEPTION 'project %: a removed site still has member work orders', NEW.code USING ERRCODE = 'WW001', CONSTRAINT = 'ck_project_sites_members';
    END IF;
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_project_state BEFORE INSERT OR UPDATE ON app.project
  FOR EACH ROW EXECUTE FUNCTION app.tg_project_state();

-- ---------------------------------------------------------------- 3. work_order.project_id (membership)
ALTER TABLE app.work_order ADD COLUMN project_id uuid;
ALTER TABLE app.work_order ADD CONSTRAINT fk_work_order_project_id FOREIGN KEY (org_id, project_id) REFERENCES app.project (org_id, id) NOT VALID;
ALTER TABLE app.work_order VALIDATE CONSTRAINT fk_work_order_project_id;
CREATE INDEX ix_work_order_project_id ON app.work_order (org_id, project_id) WHERE project_id IS NOT NULL;

-- spec 5.2, MB1, MB2 and K147 at the database floor (WW001, labelled; the service answers 409, or 422 for the parent rule).
-- Fires after tg_work_order_closed_freeze (name order), so a Closed or imported order reports its seal first.
CREATE FUNCTION app.tg_work_order_project() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  joining boolean;
  p_state text;
  p_sites uuid[];
  parent_project uuid;
BEGIN
  IF TG_OP = 'INSERT' THEN
    IF NEW.project_id IS NULL THEN
      RETURN NEW;
    END IF;
    joining := true;
  ELSE
    joining := NEW.project_id IS DISTINCT FROM OLD.project_id;
    IF NOT joining AND (NEW.project_id IS NULL OR NEW.parent_work_order_id IS NOT DISTINCT FROM OLD.parent_work_order_id) THEN
      RETURN NEW;
    END IF;
  END IF;

  IF joining THEN
    -- a terminal or imported order neither joins nor leaves a project
    IF (TG_OP = 'INSERT' AND (NEW.status IN ('closed','cancelled','declined') OR NEW.imported))
       OR (TG_OP = 'UPDATE' AND (OLD.status IN ('closed','cancelled','declined') OR OLD.imported)) THEN
      RAISE EXCEPTION 'work order %: a closed, cancelled, declined or imported order cannot join or leave a project', NEW.number
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_work_order_project_order_state';
    END IF;
    -- leaving: not from a Closed or Cancelled project (MB2)
    IF TG_OP = 'UPDATE' AND OLD.project_id IS NOT NULL THEN
      SELECT p.state INTO p_state FROM app.project p WHERE p.org_id = OLD.org_id AND p.id = OLD.project_id FOR SHARE;
      IF p_state IN ('closed','cancelled') THEN
        RAISE EXCEPTION 'work order %: its project is % and its members cannot change', NEW.number, p_state
          USING ERRCODE = 'WW001', CONSTRAINT = 'ck_work_order_project_state';
      END IF;
    END IF;
    -- joining: a Draft or Active project of the order's site (MB1); a missing project is the key's error
    IF NEW.project_id IS NOT NULL THEN
      SELECT p.state, p.site_ids INTO p_state, p_sites FROM app.project p WHERE p.org_id = NEW.org_id AND p.id = NEW.project_id FOR SHARE;
      IF FOUND THEN
        IF p_state NOT IN ('draft','active') THEN
          RAISE EXCEPTION 'work order %: a project that is % takes no new member', NEW.number, p_state
            USING ERRCODE = 'WW001', CONSTRAINT = 'ck_work_order_project_state';
        END IF;
        IF NOT (NEW.site_id = ANY (p_sites)) THEN
          RAISE EXCEPTION 'work order %: its site is not a site of the project', NEW.number
            USING ERRCODE = 'WW001', CONSTRAINT = 'ck_work_order_project_site';
        END IF;
      END IF;
    END IF;
  END IF;

  -- K147 / WOM-61-AC2: an order and its parent are never in different projects
  IF NEW.project_id IS NOT NULL THEN
    IF NEW.parent_work_order_id IS NOT NULL THEN
      SELECT w.project_id INTO parent_project FROM app.work_order w
        WHERE w.org_id = NEW.org_id AND w.id = NEW.parent_work_order_id FOR SHARE;
      IF parent_project IS NOT NULL AND parent_project <> NEW.project_id THEN
        RAISE EXCEPTION 'work order %: its parent order is in a different project', NEW.number
          USING ERRCODE = 'WW001', CONSTRAINT = 'ck_work_order_project_parent';
      END IF;
    END IF;
    IF TG_OP = 'UPDATE' AND joining AND EXISTS (
         SELECT 1 FROM app.work_order c
         WHERE c.org_id = NEW.org_id AND c.parent_work_order_id = NEW.id AND c.project_id IS NOT NULL AND c.project_id <> NEW.project_id) THEN
      RAISE EXCEPTION 'work order %: one of its follow-up orders is in a different project', NEW.number
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_work_order_project_parent';
    END IF;
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_work_order_project BEFORE INSERT OR UPDATE OF project_id, parent_work_order_id ON app.work_order
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_project();
