-- M086 (Run 9 round R1, PEN-10 review task with a clock; Functional Spec Pack enablement R1 sections 2.1, 3, 8; Addendum D1, D4, D28,
-- D29; build fork K509). Additive only: M001-M085 are not edited. Two new, empty tenant tables.
-- 1. app.review_task_template: a review a pack's content (or an administrator) defines: the assignee role, the clock template code of
--    its due clock, the subject kinds, batch, signature and justification settings, an optional creating event. active > retired.
-- 2. app.review_task: one review on one subject (or one batch). open > done | cancelled; its due clock is an ordinary deadline clock with
--    subject_kind review_task (M085). One open task per template and subject (event-created tasks are idempotent).
-- Both follow M080: composite primary key, UUIDv7, every foreign key carries org_id, FORCE RLS ww_tenant_isolation, no DELETE grant.
-- Locks: two new, empty tables; foreign keys take SHARE ROW EXCLUSIVE on app.role, app.site, app.app_user, app.work_order_clock briefly.

-- ---------------------------------------------------------------- 1. review_task_template
CREATE TABLE app.review_task_template (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  code text CHECK (code ~ '^[a-z][a-z0-9_]*(\.[a-z0-9_]+)*$' AND length(code) <= 120) NOT NULL,
  name text CHECK (char_length(btrim(name)) BETWEEN 3 AND 200) NOT NULL,
  version integer DEFAULT 1 CHECK (version >= 1) NOT NULL,
  assignee_role_id uuid NOT NULL,
  clock_template_code text CHECK (clock_template_code ~ '^[a-z][a-z0-9_.]{2,119}$') NOT NULL,
  subject_kinds text[] DEFAULT '{}' NOT NULL,
  batch_allowed boolean DEFAULT false NOT NULL,
  signature_required boolean DEFAULT false NOT NULL,
  justification_min_length integer DEFAULT 0 CHECK (justification_min_length BETWEEN 0 AND 1000) NOT NULL,
  create_on_event_code text CHECK (create_on_event_code IS NULL OR char_length(btrim(create_on_event_code)) BETWEEN 1 AND 120),
  pack_code text CHECK (pack_code IS NULL OR pack_code ~ '^[a-z][a-z0-9_]{1,59}$'),
  status text DEFAULT 'active' CHECK (status IN ('active','retired')) NOT NULL,
  retired_at timestamptz,
  retired_by uuid,
  retire_reason text CHECK (retire_reason IS NULL OR char_length(btrim(retire_reason)) BETWEEN 1 AND 500),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.review_task_template ADD CONSTRAINT pk_review_task_template PRIMARY KEY (org_id, id);
ALTER TABLE app.review_task_template ADD CONSTRAINT uq_review_task_template_code UNIQUE (org_id, code);
ALTER TABLE app.review_task_template ADD CONSTRAINT ck_review_task_template_subject_kinds CHECK (
  array_position(subject_kinds, NULL) IS NULL AND subject_kinds <@ ARRAY['work_order','calc_run','asset','location','pack_record']::text[]);
ALTER TABLE app.review_task_template ADD CONSTRAINT ck_review_task_template_retired CHECK ((status = 'retired') = (retired_at IS NOT NULL AND retired_by IS NOT NULL));
ALTER TABLE app.review_task_template ADD CONSTRAINT fk_review_task_template_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.review_task_template ADD CONSTRAINT fk_review_task_template_assignee_role_id FOREIGN KEY (org_id, assignee_role_id) REFERENCES app.role (org_id, id);
ALTER TABLE app.review_task_template ADD CONSTRAINT fk_review_task_template_retired_by FOREIGN KEY (org_id, retired_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_review_task_template_assignee_role_id ON app.review_task_template (org_id, assignee_role_id);
CREATE INDEX ix_review_task_template_retired_by ON app.review_task_template (org_id, retired_by) WHERE retired_by IS NOT NULL;
CREATE INDEX ix_review_task_template_event ON app.review_task_template (org_id, create_on_event_code) WHERE create_on_event_code IS NOT NULL AND status = 'active';
ALTER TABLE app.review_task_template ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.review_task_template FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.review_task_template AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.review_task_template FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.review_task_template TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.review_task_template FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.review_task_template FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.review_task_template FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.review_task_template FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('code', 'pack_code', 'created_at', 'created_by');
-- a retired template never changes again (WW001)
CREATE FUNCTION app.tg_review_task_template_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.status = 'retired' AND (to_jsonb(NEW) - ARRAY['row_version','updated_at','updated_by']) IS DISTINCT FROM (to_jsonb(OLD) - ARRAY['row_version','updated_at','updated_by']) THEN
    RAISE EXCEPTION 'review task template % is retired and cannot change', OLD.id USING ERRCODE = 'WW001', CONSTRAINT = 'ck_review_task_template_final';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_review_task_template_guard BEFORE UPDATE ON app.review_task_template FOR EACH ROW EXECUTE FUNCTION app.tg_review_task_template_guard();

-- ---------------------------------------------------------------- 2. review_task
CREATE TABLE app.review_task (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  site_id uuid NOT NULL,
  template_id uuid NOT NULL,
  subject_kind text CHECK (subject_kind IN ('work_order','calc_run','asset','location','pack_record','batch')) NOT NULL,
  subject_id uuid,
  batch_ref text CHECK (batch_ref IS NULL OR char_length(btrim(batch_ref)) BETWEEN 1 AND 200),
  batch_items jsonb CHECK (batch_items IS NULL OR jsonb_typeof(batch_items) = 'array'),
  source_event_ref text CHECK (source_event_ref IS NULL OR char_length(btrim(source_event_ref)) BETWEEN 1 AND 200),
  assignee_role_id uuid NOT NULL,
  claimed_by uuid,
  claimed_at timestamptz,
  state text DEFAULT 'open' CHECK (state IN ('open','done','cancelled')) NOT NULL,
  clock_id uuid,
  outcome text CHECK (outcome IS NULL OR char_length(btrim(outcome)) BETWEEN 1 AND 4000),
  completed_by uuid,
  completed_at timestamptz,
  cancel_reason text CHECK (cancel_reason IS NULL OR char_length(btrim(cancel_reason)) BETWEEN 1 AND 1000),
  record_signature_id uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.review_task ADD CONSTRAINT pk_review_task PRIMARY KEY (org_id, id);
-- exactly one of a subject or a batch
ALTER TABLE app.review_task ADD CONSTRAINT ck_review_task_subject CHECK (
  ((subject_kind = 'batch') = (batch_ref IS NOT NULL)) AND num_nonnulls(subject_id, batch_ref) = 1 AND ((batch_ref IS NULL) = (batch_items IS NULL)));
ALTER TABLE app.review_task ADD CONSTRAINT ck_review_task_done CHECK ((state = 'done') = (completed_by IS NOT NULL AND completed_at IS NOT NULL AND outcome IS NOT NULL));
ALTER TABLE app.review_task ADD CONSTRAINT ck_review_task_cancelled CHECK ((state = 'cancelled') = (cancel_reason IS NOT NULL));
ALTER TABLE app.review_task ADD CONSTRAINT ck_review_task_claim CHECK ((claimed_by IS NULL) = (claimed_at IS NULL));
ALTER TABLE app.review_task ADD CONSTRAINT fk_review_task_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.review_task ADD CONSTRAINT fk_review_task_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.review_task ADD CONSTRAINT fk_review_task_template_id FOREIGN KEY (org_id, template_id) REFERENCES app.review_task_template (org_id, id);
ALTER TABLE app.review_task ADD CONSTRAINT fk_review_task_assignee_role_id FOREIGN KEY (org_id, assignee_role_id) REFERENCES app.role (org_id, id);
ALTER TABLE app.review_task ADD CONSTRAINT fk_review_task_claimed_by FOREIGN KEY (org_id, claimed_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.review_task ADD CONSTRAINT fk_review_task_completed_by FOREIGN KEY (org_id, completed_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.review_task ADD CONSTRAINT fk_review_task_clock_id FOREIGN KEY (org_id, clock_id) REFERENCES app.work_order_clock (org_id, id);
-- one open task per template and subject (event-created tasks are idempotent)
CREATE UNIQUE INDEX ux_review_task_open_subject ON app.review_task (org_id, template_id, subject_kind, subject_id) WHERE state = 'open' AND subject_id IS NOT NULL;
CREATE UNIQUE INDEX ux_review_task_source_event ON app.review_task (org_id, template_id, source_event_ref) WHERE source_event_ref IS NOT NULL;
CREATE INDEX ix_review_task_queue ON app.review_task (org_id, site_id, assignee_role_id, state);
CREATE INDEX ix_review_task_template_id ON app.review_task (org_id, template_id);
CREATE INDEX ix_review_task_assignee_role_id ON app.review_task (org_id, assignee_role_id);
CREATE INDEX ix_review_task_claimed_by ON app.review_task (org_id, claimed_by) WHERE claimed_by IS NOT NULL;
CREATE INDEX ix_review_task_completed_by ON app.review_task (org_id, completed_by) WHERE completed_by IS NOT NULL;
CREATE INDEX ix_review_task_clock_id ON app.review_task (org_id, clock_id) WHERE clock_id IS NOT NULL;
ALTER TABLE app.review_task ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.review_task FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.review_task AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.review_task FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.review_task TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.review_task FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.review_task FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.review_task FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.review_task FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'site_id', 'template_id', 'subject_kind', 'subject_id', 'batch_ref', 'batch_items', 'source_event_ref', 'assignee_role_id', 'created_at', 'created_by');
-- open > done | cancelled; a done or cancelled task never changes again (WW001)
CREATE FUNCTION app.tg_review_task_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.state IN ('done','cancelled') AND (to_jsonb(NEW) - ARRAY['row_version','updated_at','updated_by']) IS DISTINCT FROM (to_jsonb(OLD) - ARRAY['row_version','updated_at','updated_by']) THEN
    RAISE EXCEPTION 'review task % is % and cannot change', OLD.id, OLD.state USING ERRCODE = 'WW001', CONSTRAINT = 'ck_review_task_final';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_review_task_guard BEFORE UPDATE ON app.review_task FOR EACH ROW EXECUTE FUNCTION app.tg_review_task_guard();
