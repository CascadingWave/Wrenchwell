-- M035 (Run 3 round R3a: WRQ-06, WRQ-07, WRQ-08, WRQ-09, WRQ-13, WRQ-15, WOM-01 AC1, PEN-16 AC5, SF-20; Functional Spec
-- Requests v1 sections 4.4, 8.4, 9 and 12, Comments v1 sections 3 to 5, Work Orders v1 section 4.2; R3a contract forks F39,
-- F40, F41, F44, F46). Additive only; M001-M034 are not edited.
-- Three tenant-owned tables, each with composite primary key (org_id, id), UUIDv7 ids, RLS ENABLE + FORCE with
-- ww_tenant_isolation, REVOKE ALL FROM PUBLIC, tg_bump_row_version, tg_reject_truncate and tg_immutable_keys, the common
-- audit columns, client_time and device_id. Every foreign key carries org_id.
-- 1. app.comment (F39; Comments spec 3.1, the full field list so R5 adds only its child tables): a comment on a request or a
--    work order (subject_type CHECK, widened when more subjects are wired). visibility internal (default, R-11) or
--    requester; kind comment, info_request or requester_reply (the last two always requester,
--    ck_comment_requester_kind); status posted or hidden (hidden_at, hidden_by and hide_reason together). author_kind user
--    or contact (the anonymous requester, replies only). origin_comment_id marks the conversion copy (one copy per
--    subject, ux_comment_origin). tg_comment_visibility_one_way (WW001): requester never returns to internal and
--    first_shown_to_requester_at, once set, never changes. tg_comment_body_guard (WW001): the body changes only with
--    edit_count + 1 and never on a hidden comment (R5 adds the revision rows). tg_comment_subject_check (AFTER INSERT OR
--    UPDATE, so row-level security decides first): the subject exists in the same organization (23503) and a
--    requester comment needs a subject with a requester (23514). Retention follows the request (record type
--    comment follows work_request on subject_id): DELETE only inside a retention purge (rules.tg_guard_retention_delete,
--    WW002); a work order's comment has no request stamp and is never purgeable.
-- 2. app.contact_mail_outbox (F40): one email to a request's anonymous contact, enqueued in the request's transaction and
--    sent by the Worker with retry and backoff. No address and no message text are stored: the address is read from
--    request_contact at send time; payload holds ids and codes only (ck_contact_mail_outbox_payload refuses the top-level
--    keys description, submitted_description, email, contact_email, address, recipient, internal_text, internal_note);
--    last_error_class is a lower-case code (no message text, no address). kind digest collapses status notices over the
--    daily cap into one row per request and day (ux_contact_mail_outbox_digest). The contact belongs to the request
--    (fk_contact_mail_outbox_contact_id on (org_id, contact_id, request_id), DEFERRABLE, so a purge may remove the contact
--    first). Retention follows the request (record type contact_mail_outbox): DELETE only inside a retention purge.
-- 3. app.work_order_attachment (F41; Work Orders spec 4.2): a stored file linked to a work order (label before, after or
--    none; step_id and addendum_id have no foreign key until their tables exist). request_attachment_id names the request
--    attachment a conversion linked (the same file, never a copy). One link per order and file. Never deleted
--    (tg_reject_delete, no DELETE grant); tg_work_order_child_sealed rejects an insert or update while the order is closed.
-- 4. Retention purge (F44, PEN-16 AC5, spec 12): app.work_request, request_contact, request_attachment and
--    request_status_history swap tg_reject_delete for rules.tg_guard_retention_delete and gain the DELETE grant for
--    ww_app, the pattern of the purge-supported app.file_object (M003): a DELETE is refused (WW002) unless the session
--    names a purge record (app.purge_record_id) of an approved purge policy of the type, the record's stamp is eligible and
--    expired and no legal hold covers it. tg_request_purge_terminal (WW002): an open request (new, in review, needs
--    information, held, awaiting confirmation, pending second review) is never purged, so a restored spam request stays.
--    rules.retention_policy.trigger_event CHECK gains 'spam_marked': the platform default policy of work_request (30 days
--    from the spam marking, rule requests.spam_retention_days, own_event anchor) is seeded by SystemSeeder
--    (system-seed.json retention_defaults), not here (the record type does not exist when a fresh database migrates).
-- 5. audit.audit_event (F46, SF-20): actor_kind CHECK gains 'contact' and source CHECK gains 'public' (drop and re-add of
--    the named constraints; partitions inherit them; existing rows already satisfy the wider lists; the hash chain is
--    unaffected). actor_id drops NOT NULL (contract F46: a contact action carries no actor id; the partitions follow the
--    parent). The writer, the entity (AuditEvent.ActorId) and the canonical hash form must accept a null actor id.
-- Record types comment, contact_mail_outbox and work_order_attachment, rule set requests.triage and the config list
-- "Request decline reason" are seeded by SystemSeeder and the Config baseline, not here.

-- ---------------------------------------------------------------- 1. comment
CREATE TABLE app.comment (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  subject_type text CHECK (subject_type IN ('request','work_order')) NOT NULL,
  subject_id uuid NOT NULL,
  site_id uuid NOT NULL,
  author_kind text CHECK (author_kind IN ('user','contact')) NOT NULL,
  author_user_id uuid,
  author_contact_id uuid,
  body text CHECK (char_length(body) BETWEEN 1 AND 4000) NOT NULL,
  visibility text DEFAULT 'internal' CHECK (visibility IN ('internal','requester')) NOT NULL,
  visibility_changed_at timestamptz,
  first_shown_to_requester_at timestamptz,
  kind text DEFAULT 'comment' CHECK (kind IN ('comment','info_request','requester_reply')) NOT NULL,
  status text DEFAULT 'posted' CHECK (status IN ('posted','hidden')) NOT NULL,
  hidden_at timestamptz,
  hidden_by uuid,
  hide_reason text CHECK (hide_reason IS NULL OR char_length(hide_reason) BETWEEN 1 AND 1000),
  edited_at timestamptz,
  edit_count integer DEFAULT 0 CHECK (edit_count >= 0) NOT NULL,
  after_seal boolean DEFAULT false NOT NULL,
  origin_comment_id uuid,
  occurred_at timestamptz NOT NULL,
  recorded_at timestamptz DEFAULT now() NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100)
);
ALTER TABLE app.comment ADD CONSTRAINT pk_comment PRIMARY KEY (org_id, id);
ALTER TABLE app.comment ADD CONSTRAINT ck_comment_requester_kind CHECK (kind NOT IN ('info_request','requester_reply') OR visibility = 'requester');
ALTER TABLE app.comment ADD CONSTRAINT ck_comment_author CHECK ((author_kind = 'user' AND author_user_id IS NOT NULL AND author_contact_id IS NULL) OR (author_kind = 'contact' AND author_contact_id IS NOT NULL AND author_user_id IS NULL AND kind = 'requester_reply'));
ALTER TABLE app.comment ADD CONSTRAINT ck_comment_hidden CHECK ((status = 'hidden') = (hidden_at IS NOT NULL) AND num_nonnulls(hidden_at, hidden_by, hide_reason) IN (0, 3));
ALTER TABLE app.comment ADD CONSTRAINT ck_comment_shown CHECK ((visibility_changed_at IS NULL AND first_shown_to_requester_at IS NULL) OR visibility = 'requester');
ALTER TABLE app.comment ADD CONSTRAINT ck_comment_edited CHECK ((edit_count = 0) = (edited_at IS NULL));
ALTER TABLE app.comment ADD CONSTRAINT ck_comment_not_own_origin CHECK (origin_comment_id IS DISTINCT FROM id);
ALTER TABLE app.comment ADD CONSTRAINT fk_comment_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.comment ADD CONSTRAINT fk_comment_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.comment ADD CONSTRAINT fk_comment_author_user_id FOREIGN KEY (org_id, author_user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.comment ADD CONSTRAINT fk_comment_author_contact_id FOREIGN KEY (org_id, author_contact_id) REFERENCES app.request_contact (org_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE app.comment ADD CONSTRAINT fk_comment_hidden_by FOREIGN KEY (org_id, hidden_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.comment ADD CONSTRAINT fk_comment_origin_comment_id FOREIGN KEY (org_id, origin_comment_id) REFERENCES app.comment (org_id, id);
CREATE INDEX ix_comment_subject ON app.comment (org_id, subject_type, subject_id, occurred_at);
CREATE INDEX ix_comment_subject_id ON app.comment (org_id, subject_id);
CREATE INDEX ix_comment_site_id ON app.comment (org_id, site_id);
CREATE INDEX ix_comment_author_user_id ON app.comment (org_id, author_user_id) WHERE author_user_id IS NOT NULL;
CREATE INDEX ix_comment_author_contact_id ON app.comment (org_id, author_contact_id) WHERE author_contact_id IS NOT NULL;
CREATE INDEX ix_comment_hidden_by ON app.comment (org_id, hidden_by) WHERE hidden_by IS NOT NULL;
CREATE UNIQUE INDEX ux_comment_origin ON app.comment (org_id, subject_type, subject_id, origin_comment_id) WHERE origin_comment_id IS NOT NULL;
CREATE INDEX ix_comment_origin_comment_id ON app.comment (org_id, origin_comment_id) WHERE origin_comment_id IS NOT NULL;
ALTER TABLE app.comment ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.comment FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.comment AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.comment FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE, DELETE ON app.comment TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.comment FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_guard_retention_delete BEFORE DELETE ON app.comment FOR EACH ROW EXECUTE FUNCTION rules.tg_guard_retention_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.comment FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.comment FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('subject_type', 'subject_id', 'site_id', 'author_kind', 'author_user_id', 'author_contact_id', 'kind', 'origin_comment_id', 'after_seal', 'occurred_at', 'created_at', 'created_by');

-- Comments spec 3.2 item 3 and state row C3: visibility is one-way (internal -> requester); the moment a comment was
-- first delivered on a requester path is kept
CREATE FUNCTION app.tg_comment_visibility_one_way() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.visibility = 'requester' AND NEW.visibility <> 'requester' THEN
    RAISE EXCEPTION 'a requester-visible comment cannot return to internal; hide it instead' USING ERRCODE = 'WW001';
  END IF;
  IF OLD.first_shown_to_requester_at IS NOT NULL AND NEW.first_shown_to_requester_at IS DISTINCT FROM OLD.first_shown_to_requester_at THEN
    RAISE EXCEPTION 'first_shown_to_requester_at of a comment never changes once set' USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_comment_visibility_one_way BEFORE UPDATE ON app.comment
  FOR EACH ROW EXECUTE FUNCTION app.tg_comment_visibility_one_way();

-- Comments spec 3.2 item 4: the body changes only as an edit (edit_count + 1) and never on a hidden comment
CREATE FUNCTION app.tg_comment_body_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.body IS DISTINCT FROM OLD.body THEN
    IF OLD.status = 'hidden' THEN
      RAISE EXCEPTION 'the text of a hidden comment cannot change' USING ERRCODE = 'WW001';
    END IF;
    IF NEW.edit_count <> OLD.edit_count + 1 THEN
      RAISE EXCEPTION 'the text of a comment changes only as an edit (edit_count + 1)' USING ERRCODE = 'WW001';
    END IF;
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_comment_body_guard BEFORE UPDATE ON app.comment
  FOR EACH ROW EXECUTE FUNCTION app.tg_comment_body_guard();

-- Comments spec 2 item 1 and 3.2 item 2: the subject is a record of the same organization, and a requester-visible comment
-- needs a subject with a requester (a request; a work order with a request, a requester user or a requester contact).
-- AFTER the row is written, so the row-level security check of the insert decides first (42501 for another org's row).
CREATE FUNCTION app.tg_comment_subject_check() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE has_requester boolean;
BEGIN
  IF NEW.subject_type = 'request' THEN
    SELECT true INTO has_requester FROM app.work_request r WHERE r.org_id = NEW.org_id AND r.id = NEW.subject_id;
  ELSE
    SELECT (w.request_id IS NOT NULL OR w.requester_user_id IS NOT NULL OR w.requester_contact_id IS NOT NULL) INTO has_requester
    FROM app.work_order w WHERE w.org_id = NEW.org_id AND w.id = NEW.subject_id;
  END IF;
  IF has_requester IS NULL THEN
    RAISE EXCEPTION 'comment subject % % is not a record of this organization', NEW.subject_type, NEW.subject_id USING ERRCODE = '23503';
  END IF;
  IF NEW.visibility = 'requester' AND NOT has_requester THEN
    RAISE EXCEPTION 'a requester-visible comment needs a subject with a requester' USING ERRCODE = '23514';
  END IF;
  RETURN NULL;
END $$;
CREATE TRIGGER tg_comment_subject_check AFTER INSERT OR UPDATE OF subject_id, visibility ON app.comment
  FOR EACH ROW EXECUTE FUNCTION app.tg_comment_subject_check();

-- ---------------------------------------------------------------- 2. contact_mail_outbox
CREATE TABLE app.contact_mail_outbox (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  request_id uuid NOT NULL,
  contact_id uuid NOT NULL,
  kind text CHECK (kind IN ('confirm','status_link','notice','info_requested','resend','digest')) NOT NULL,
  payload jsonb DEFAULT '{}'::jsonb NOT NULL,
  digest_date date,
  attempts integer DEFAULT 0 CHECK (attempts >= 0) NOT NULL,
  next_attempt_at timestamptz DEFAULT now() NOT NULL,
  sent_at timestamptz,
  failed_at timestamptz,
  last_error_class text CHECK (last_error_class IS NULL OR last_error_class ~ '^[a-z][a-z0-9_.]{0,59}$'),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100)
);
ALTER TABLE app.contact_mail_outbox ADD CONSTRAINT pk_contact_mail_outbox PRIMARY KEY (org_id, id);
ALTER TABLE app.contact_mail_outbox ADD CONSTRAINT ck_contact_mail_outbox_payload CHECK (jsonb_typeof(payload) = 'object' AND NOT (payload ?| ARRAY['description','submitted_description','email','contact_email','address','recipient','internal_text','internal_note']));
ALTER TABLE app.contact_mail_outbox ADD CONSTRAINT ck_contact_mail_outbox_outcome CHECK (sent_at IS NULL OR failed_at IS NULL);
ALTER TABLE app.contact_mail_outbox ADD CONSTRAINT ck_contact_mail_outbox_digest CHECK ((kind = 'digest') = (digest_date IS NOT NULL));
ALTER TABLE app.contact_mail_outbox ADD CONSTRAINT fk_contact_mail_outbox_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.contact_mail_outbox ADD CONSTRAINT fk_contact_mail_outbox_request_id FOREIGN KEY (org_id, request_id) REFERENCES app.work_request (org_id, id);
ALTER TABLE app.contact_mail_outbox ADD CONSTRAINT fk_contact_mail_outbox_contact_id FOREIGN KEY (org_id, contact_id, request_id) REFERENCES app.request_contact (org_id, id, request_id) DEFERRABLE INITIALLY DEFERRED;
CREATE INDEX ix_contact_mail_outbox_due ON app.contact_mail_outbox (org_id, next_attempt_at) WHERE sent_at IS NULL AND failed_at IS NULL;
CREATE INDEX ix_contact_mail_outbox_request ON app.contact_mail_outbox (org_id, request_id, created_at);
CREATE INDEX ix_contact_mail_outbox_contact_id ON app.contact_mail_outbox (org_id, contact_id);
CREATE UNIQUE INDEX ux_contact_mail_outbox_digest ON app.contact_mail_outbox (org_id, request_id, digest_date) WHERE kind = 'digest';
ALTER TABLE app.contact_mail_outbox ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.contact_mail_outbox FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.contact_mail_outbox AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.contact_mail_outbox FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE, DELETE ON app.contact_mail_outbox TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.contact_mail_outbox FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_guard_retention_delete BEFORE DELETE ON app.contact_mail_outbox FOR EACH ROW EXECUTE FUNCTION rules.tg_guard_retention_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.contact_mail_outbox FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.contact_mail_outbox FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('request_id', 'contact_id', 'kind', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 3. work_order_attachment
CREATE TABLE app.work_order_attachment (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  work_order_id uuid NOT NULL,
  file_id uuid NOT NULL,
  label text DEFAULT 'none' CHECK (label IN ('before','after','none')) NOT NULL,
  step_id uuid,
  addendum_id uuid,
  request_attachment_id uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100)
);
ALTER TABLE app.work_order_attachment ADD CONSTRAINT pk_work_order_attachment PRIMARY KEY (org_id, id);
ALTER TABLE app.work_order_attachment ADD CONSTRAINT uq_work_order_attachment_file UNIQUE (org_id, work_order_id, file_id);
ALTER TABLE app.work_order_attachment ADD CONSTRAINT fk_work_order_attachment_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.work_order_attachment ADD CONSTRAINT fk_work_order_attachment_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.work_order_attachment ADD CONSTRAINT fk_work_order_attachment_file_id FOREIGN KEY (org_id, file_id) REFERENCES app.file_object (org_id, id);
ALTER TABLE app.work_order_attachment ADD CONSTRAINT fk_work_order_attachment_request_attachment_id FOREIGN KEY (org_id, request_attachment_id) REFERENCES app.request_attachment (org_id, id);
CREATE INDEX ix_work_order_attachment_file_id ON app.work_order_attachment (org_id, file_id);
CREATE INDEX ix_work_order_attachment_request_attachment_id ON app.work_order_attachment (org_id, request_attachment_id) WHERE request_attachment_id IS NOT NULL;
ALTER TABLE app.work_order_attachment ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.work_order_attachment FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.work_order_attachment AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.work_order_attachment FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.work_order_attachment TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.work_order_attachment FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.work_order_attachment FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.work_order_attachment FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order_attachment FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('work_order_id', 'file_id', 'request_attachment_id', 'created_at', 'created_by');
CREATE TRIGGER tg_work_order_child_sealed BEFORE INSERT OR UPDATE ON app.work_order_attachment
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_child_sealed();

-- ---------------------------------------------------------------- 4. retention purge of requests (F44)
-- the pattern of the purge-supported app.file_object (M003): DELETE granted to ww_app, every DELETE goes through
-- rules.tg_guard_retention_delete (WW002 outside an approved purge of an eligible, unheld, expired record)
DROP TRIGGER tg_reject_delete ON app.work_request;
CREATE TRIGGER tg_guard_retention_delete BEFORE DELETE ON app.work_request FOR EACH ROW EXECUTE FUNCTION rules.tg_guard_retention_delete();
GRANT DELETE ON app.work_request TO ww_app;
DROP TRIGGER tg_reject_delete ON app.request_contact;
CREATE TRIGGER tg_guard_retention_delete BEFORE DELETE ON app.request_contact FOR EACH ROW EXECUTE FUNCTION rules.tg_guard_retention_delete();
GRANT DELETE ON app.request_contact TO ww_app;
DROP TRIGGER tg_reject_delete ON app.request_attachment;
CREATE TRIGGER tg_guard_retention_delete BEFORE DELETE ON app.request_attachment FOR EACH ROW EXECUTE FUNCTION rules.tg_guard_retention_delete();
GRANT DELETE ON app.request_attachment TO ww_app;
DROP TRIGGER tg_reject_delete ON app.request_status_history;
CREATE TRIGGER tg_guard_retention_delete BEFORE DELETE ON app.request_status_history FOR EACH ROW EXECUTE FUNCTION rules.tg_guard_retention_delete();
GRANT DELETE ON app.request_status_history TO ww_app;

-- an open request is never purged (spec 4.4 T18 restore before purge, T25 terminal records only); WW002 for every role
CREATE FUNCTION app.tg_request_purge_terminal() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.status NOT IN ('converted','declined','duplicate','withdrawn','spam') THEN
    RAISE EXCEPTION 'request % is % and cannot be purged; only a terminal request is purged', OLD.reference_code, OLD.status USING ERRCODE = 'WW002';
  END IF;
  RETURN OLD;
END $$;
CREATE TRIGGER tg_request_purge_terminal BEFORE DELETE ON app.work_request
  FOR EACH ROW EXECUTE FUNCTION app.tg_request_purge_terminal();

-- the spam policy's trigger event (spec 8.4, R-10): retention counted from the spam marking
ALTER TABLE rules.retention_policy DROP CONSTRAINT retention_policy_trigger_event_check;
ALTER TABLE rules.retention_policy ADD CONSTRAINT retention_policy_trigger_event_check CHECK (trigger_event IN ('created','closed','cancelled','retired','left_control','deactivated','superseded','spam_marked'));

-- ---------------------------------------------------------------- 5. audit actor and source (F46, SF-20)
ALTER TABLE audit.audit_event DROP CONSTRAINT audit_event_actor_kind_check;
ALTER TABLE audit.audit_event ADD CONSTRAINT audit_event_actor_kind_check CHECK (actor_kind IN ('user','service_account','system_job','operator','ai','contact'));
ALTER TABLE audit.audit_event DROP CONSTRAINT audit_event_source_check;
ALTER TABLE audit.audit_event ADD CONSTRAINT audit_event_source_check CHECK (source IN ('ui','api','import_batch','migration','job','public'));
ALTER TABLE audit.audit_event ALTER COLUMN actor_id DROP NOT NULL;
