-- M040 (Run 3 round R5b: WOM-57, WOM-58, WOM-59, WOM-60, WOM-64, E4-COMMENTS, PEN-13; Functional Spec Comments v1
-- sections 3, 5, 7, 8 and 12; R5b contract forks F76, F77, F80, F81, F82). Additive only; M001-M039 are not edited.
-- app.comment (M035) already holds every field of Comments spec 3.1 (after_seal, edit_count, edited_at,
-- first_shown_to_requester_at, visibility_changed_at, hidden_at, hidden_by, hide_reason, origin_comment_id, occurred_at,
-- recorded_at, client_time, device_id): no column is added to it here.
-- Three tenant-owned child tables of app.comment, each with composite primary key (org_id, id), UUIDv7 ids, RLS ENABLE +
-- FORCE with ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE grant, tg_bump_row_version, tg_reject_truncate,
-- tg_immutable_keys and the common audit columns. Every foreign key carries org_id. Comments are allowed after the seal
-- (spec 8, F80), so none of the three carries tg_work_order_child_sealed.
-- Retention (F82, spec 12): the three follow their comment (record types comment_revision, comment_mention and
-- comment_attachment follow comment on comment_id, registered by SystemSeeder). They are never deleted on their own: the
-- key to the comment is ON DELETE CASCADE and tg_comment_child_delete (WW002, every role) lets a row go only when its
-- comment is already gone inside a retention purge (app.purge_record_id set), i.e. only as the cascade of a comment
-- delete that passed rules.tg_guard_retention_delete (approved purge, eligible expired stamp, no legal hold). The shared
-- delete guard is not used on them: it resolves one follows level only (comment -> work_request would need two).
-- 1. app.comment_revision (spec 3.2 item 7, C2, section 7): append-only, one row per edit holding the text before it
--    (prior_body), the version it produced (1 = the first edit; equals the comment's edit_count after the edit), who
--    edited and when. ww_app holds SELECT and INSERT only; tg_reject_update (WW001) stops every role.
-- 2. app.comment_mention (spec 3.2 item 7, section 6, C2, C6; F77): one row per person a comment notifies through a
--    mention: kind user (user_id named directly) or role (source_role_id named; user_id one member resolved at post time, the
--    snapshot; nobody outside the snapshot is ever added for it). One row per comment and person (ux_comment_mention_user).
--    added_in_edit: the edit_count at which the person was mentioned (0 = at post). removed_at and removed_in_edit
--    (together) mark a mention taken out by an edit (the row stays, nothing is un-notified). notified_at: when C6 sent
--    the notice; once set it never changes (tg_comment_mention_notified_once, WW001).
-- 3. app.comment_attachment (F81, WOM-57): a stored file (app.file_object, through the file service) attached to a
--    comment, with an optional label. One link per comment and file. A reply by an anonymous contact takes no attachment
--    (D5; tg_comment_attachment_author, WW001).
-- 4. app.comment (existing, additive triggers only):
--    tg_comment_revision_kept (constraint trigger, DEFERRABLE INITIALLY DEFERRED, spec 3.2 item 4): a body change must
--    be accompanied, by commit, by the comment_revision of that edit (version = the new edit_count, prior_body = the text
--    before it); WW001 otherwise. tg_comment_no_edit_after_seal (C2 guard, spec 8 item 3): the body of an after_seal
--    comment never changes (WW001). tg_comment_after_seal_marked (AFTER INSERT, so row-level security decides first;
--    spec 8 item 1, F80): after_seal is true exactly when the subject is a work order that is closed (WW001 otherwise);
--    the check reads the order and never locks or writes it.
-- Rule set comments.thread and the record types are seeded by SystemSeeder (system-seed.json), not here.

-- ---------------------------------------------------------------- 1. comment_revision
CREATE TABLE app.comment_revision (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  comment_id uuid NOT NULL,
  version integer CHECK (version >= 1) NOT NULL,
  prior_body text CHECK (char_length(prior_body) BETWEEN 1 AND 4000) NOT NULL,
  edited_by uuid NOT NULL,
  edited_at timestamptz NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.comment_revision ADD CONSTRAINT pk_comment_revision PRIMARY KEY (org_id, id);
ALTER TABLE app.comment_revision ADD CONSTRAINT uq_comment_revision_version UNIQUE (org_id, comment_id, version);
ALTER TABLE app.comment_revision ADD CONSTRAINT fk_comment_revision_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.comment_revision ADD CONSTRAINT fk_comment_revision_comment_id FOREIGN KEY (org_id, comment_id) REFERENCES app.comment (org_id, id) ON DELETE CASCADE;
ALTER TABLE app.comment_revision ADD CONSTRAINT fk_comment_revision_edited_by FOREIGN KEY (org_id, edited_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_comment_revision_edited_by ON app.comment_revision (org_id, edited_by);
ALTER TABLE app.comment_revision ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.comment_revision FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.comment_revision AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.comment_revision FROM PUBLIC;
GRANT SELECT, INSERT ON app.comment_revision TO ww_app;

-- ---------------------------------------------------------------- 2. comment_mention
CREATE TABLE app.comment_mention (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  comment_id uuid NOT NULL,
  kind text CHECK (kind IN ('user','role')) NOT NULL,
  user_id uuid NOT NULL,
  source_role_id uuid,
  resolved_at timestamptz DEFAULT now() NOT NULL,
  added_in_edit integer DEFAULT 0 CHECK (added_in_edit >= 0) NOT NULL,
  removed_at timestamptz,
  removed_in_edit integer CHECK (removed_in_edit IS NULL OR removed_in_edit >= 1),
  notified_at timestamptz,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.comment_mention ADD CONSTRAINT pk_comment_mention PRIMARY KEY (org_id, id);
-- a role mention names the role; a direct mention names no role
ALTER TABLE app.comment_mention ADD CONSTRAINT ck_comment_mention_kind CHECK ((kind = 'user') = (source_role_id IS NULL));
ALTER TABLE app.comment_mention ADD CONSTRAINT ck_comment_mention_removed CHECK ((removed_at IS NULL) = (removed_in_edit IS NULL) AND (removed_in_edit IS NULL OR removed_in_edit > added_in_edit));
ALTER TABLE app.comment_mention ADD CONSTRAINT fk_comment_mention_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.comment_mention ADD CONSTRAINT fk_comment_mention_comment_id FOREIGN KEY (org_id, comment_id) REFERENCES app.comment (org_id, id) ON DELETE CASCADE;
ALTER TABLE app.comment_mention ADD CONSTRAINT fk_comment_mention_user_id FOREIGN KEY (org_id, user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.comment_mention ADD CONSTRAINT fk_comment_mention_source_role_id FOREIGN KEY (org_id, source_role_id) REFERENCES app.role (org_id, id);
-- one row per comment and person (a person named directly and through a role is notified once)
CREATE UNIQUE INDEX ux_comment_mention_user ON app.comment_mention (org_id, comment_id, user_id);
CREATE INDEX ix_comment_mention_user_id ON app.comment_mention (org_id, user_id, created_at);
CREATE INDEX ix_comment_mention_source_role_id ON app.comment_mention (org_id, source_role_id) WHERE source_role_id IS NOT NULL;
-- the rate limit comments.mention_rate_per_hour counts an author's mentions over the last hour
CREATE INDEX ix_comment_mention_created_by ON app.comment_mention (org_id, created_by, created_at);
-- C6: mentions still to notify
CREATE INDEX ix_comment_mention_pending ON app.comment_mention (org_id, created_at) WHERE notified_at IS NULL AND removed_at IS NULL;
ALTER TABLE app.comment_mention ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.comment_mention FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.comment_mention AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.comment_mention FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.comment_mention TO ww_app;

-- ---------------------------------------------------------------- 3. comment_attachment
CREATE TABLE app.comment_attachment (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  comment_id uuid NOT NULL,
  file_id uuid NOT NULL,
  label text CHECK (label IS NULL OR char_length(btrim(label)) BETWEEN 1 AND 200),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100)
);
ALTER TABLE app.comment_attachment ADD CONSTRAINT pk_comment_attachment PRIMARY KEY (org_id, id);
ALTER TABLE app.comment_attachment ADD CONSTRAINT uq_comment_attachment_file UNIQUE (org_id, comment_id, file_id);
ALTER TABLE app.comment_attachment ADD CONSTRAINT fk_comment_attachment_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.comment_attachment ADD CONSTRAINT fk_comment_attachment_comment_id FOREIGN KEY (org_id, comment_id) REFERENCES app.comment (org_id, id) ON DELETE CASCADE;
ALTER TABLE app.comment_attachment ADD CONSTRAINT fk_comment_attachment_file_id FOREIGN KEY (org_id, file_id) REFERENCES app.file_object (org_id, id);
CREATE INDEX ix_comment_attachment_file_id ON app.comment_attachment (org_id, file_id);
ALTER TABLE app.comment_attachment ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.comment_attachment FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.comment_attachment AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.comment_attachment FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.comment_attachment TO ww_app;

-- ---------------------------------------------------------------- triggers of the three child tables
-- a child row goes only with its comment: inside a retention purge, as the cascade of the comment's guarded delete
-- (the comment row is already gone when the cascade reaches the child); WW002 for every role otherwise
CREATE FUNCTION app.tg_comment_child_delete() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NULLIF(current_setting('app.purge_record_id', true), '') IS NULL
     OR EXISTS (SELECT 1 FROM app.comment c WHERE c.org_id = OLD.org_id AND c.id = OLD.comment_id) THEN
    RAISE EXCEPTION 'DELETE on %.% is not permitted: the row goes only with its comment in a retention purge', TG_TABLE_SCHEMA, TG_TABLE_NAME USING ERRCODE = 'WW002';
  END IF;
  RETURN OLD;
END $$;

CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.comment_revision FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.comment_revision FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();
CREATE TRIGGER tg_comment_child_delete BEFORE DELETE ON app.comment_revision FOR EACH ROW EXECUTE FUNCTION app.tg_comment_child_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.comment_revision FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.comment_revision FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('comment_id', 'version', 'created_at', 'created_by');

CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.comment_mention FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_comment_child_delete BEFORE DELETE ON app.comment_mention FOR EACH ROW EXECUTE FUNCTION app.tg_comment_child_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.comment_mention FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.comment_mention FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'comment_id', 'kind', 'user_id', 'source_role_id', 'resolved_at', 'added_in_edit', 'created_at', 'created_by');

-- C6: a mention notice is sent once; when it was sent never changes
CREATE FUNCTION app.tg_comment_mention_notified_once() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.notified_at IS NOT NULL AND NEW.notified_at IS DISTINCT FROM OLD.notified_at THEN
    RAISE EXCEPTION 'notified_at of a comment mention never changes once set' USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_comment_mention_notified_once BEFORE UPDATE ON app.comment_mention
  FOR EACH ROW EXECUTE FUNCTION app.tg_comment_mention_notified_once();

CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.comment_attachment FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_comment_child_delete BEFORE DELETE ON app.comment_attachment FOR EACH ROW EXECUTE FUNCTION app.tg_comment_child_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.comment_attachment FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.comment_attachment FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('comment_id', 'file_id', 'created_at', 'created_by');

-- D5: an anonymous contact's reply takes no attachment. AFTER the row is written, so row-level security decides first.
CREATE FUNCTION app.tg_comment_attachment_author() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF EXISTS (SELECT 1 FROM app.comment c WHERE c.org_id = NEW.org_id AND c.id = NEW.comment_id AND c.author_kind = 'contact') THEN
    RAISE EXCEPTION 'a reply by an anonymous requester takes no attachment' USING ERRCODE = 'WW001';
  END IF;
  RETURN NULL;
END $$;
CREATE TRIGGER tg_comment_attachment_author AFTER INSERT ON app.comment_attachment
  FOR EACH ROW EXECUTE FUNCTION app.tg_comment_attachment_author();

-- ---------------------------------------------------------------- 4. app.comment: edits and the seal
-- spec 3.2 item 4: a body change is accompanied, by commit, by the revision of that edit (the text before it)
CREATE FUNCTION app.tg_comment_revision_kept() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM app.comment_revision r WHERE r.org_id = NEW.org_id AND r.comment_id = NEW.id
                 AND r.version = NEW.edit_count AND r.prior_body = OLD.body) THEN
    RAISE EXCEPTION 'an edit of comment % keeps the prior text as comment_revision version %', NEW.id, NEW.edit_count USING ERRCODE = 'WW001';
  END IF;
  RETURN NULL;
END $$;
CREATE CONSTRAINT TRIGGER tg_comment_revision_kept AFTER UPDATE OF body ON app.comment
  DEFERRABLE INITIALLY DEFERRED
  FOR EACH ROW WHEN (NEW.body IS DISTINCT FROM OLD.body) EXECUTE FUNCTION app.tg_comment_revision_kept();

-- C2 guard and spec 8 item 3: a comment posted on a sealed record is never edited
CREATE FUNCTION app.tg_comment_no_edit_after_seal() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.after_seal AND NEW.body IS DISTINCT FROM OLD.body THEN
    RAISE EXCEPTION 'a comment posted on a closed record cannot be edited; post a follow-up comment or add an addendum' USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_comment_no_edit_after_seal BEFORE UPDATE ON app.comment
  FOR EACH ROW EXECUTE FUNCTION app.tg_comment_no_edit_after_seal();

-- spec 8 item 1 (F80): after_seal is true exactly when the subject is a closed work order (every closed order, regulated
-- or not); a request is never sealed (spec 8: a terminal request still takes staff comments). Reads the order only.
CREATE FUNCTION app.tg_comment_after_seal_marked() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE sealed boolean := false;
BEGIN
  IF NEW.subject_type = 'work_order' THEN
    SELECT (w.status = 'closed') INTO sealed FROM app.work_order w WHERE w.org_id = NEW.org_id AND w.id = NEW.subject_id;
    sealed := coalesce(sealed, false);
  END IF;
  IF NEW.after_seal IS DISTINCT FROM sealed THEN
    RAISE EXCEPTION 'after_seal must be % for a comment on this %', sealed, NEW.subject_type USING ERRCODE = 'WW001';
  END IF;
  RETURN NULL;
END $$;
CREATE TRIGGER tg_comment_after_seal_marked AFTER INSERT ON app.comment
  FOR EACH ROW EXECUTE FUNCTION app.tg_comment_after_seal_marked();
