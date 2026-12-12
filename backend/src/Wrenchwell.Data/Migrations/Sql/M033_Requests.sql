-- M033 (Run 3 round R2a, Requests module: WRQ-01, WRQ-02, WRQ-03, WRQ-04, WRQ-12, MOB-03; Functional Spec Requests v1
-- sections 4.1-4.4 and 5.1; R2a contract section 2 and forks F21, F26). Additive only; M001-M032 are not edited.
-- Six tenant-owned tables, each with composite primary key (org_id, id), UUIDv7 ids, RLS ENABLE + FORCE with
-- ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE grant, tg_bump_row_version, tg_reject_delete (WW002),
-- tg_reject_truncate and tg_immutable_keys, the common audit columns, client_time and device_id. Every foreign key carries
-- org_id. Nothing is deleted (the spam purge, T25, arrives with the round that builds it and swaps the delete trigger).
-- 1. app.intake_link: a public reporting link of one site. token_hash is the SHA-256 of the link token (the plain token is
--    never stored), unique across organizations so a hash resolves to at most one link. A retired link is terminal
--    (tg_intake_link_retired_freeze, WW001): only its grace may change.
-- 2. app.intake_reviewer: designated and fallback reviewers of a link (kind), deactivated, never deleted.
-- 3. app.work_request: the request. status CHECK holds every state of spec 4.4 so later rounds need no CHECK change;
--    reference_code and submission_token_hash unique per organization; tg_request_snapshot_freeze (WW001): the submitted
--    snapshot (submitted_description, submitted_at, reference_code, source, contact_id, intake_link_id) never changes, and
--    a terminal request (converted, declined, duplicate, withdrawn, spam) changes only by an allowed transition
--    (unmerge, restore, reopen) or in its link columns. category_id has NO foreign key until the categories round (R2b).
--    contact_id references the request's own contact (org_id, contact_id, id) -> request_contact (org_id, id, request_id),
--    DEFERRABLE INITIALLY DEFERRED: the request names its contact before the contact row (which names the request) is inserted in the same transaction.
-- 4. app.request_contact: the anonymous requester of one request (one per request): name, lower-case email, optional
--    phone, confirmation and status tokens stored only as SHA-256 hashes.
-- 5. app.request_attachment: a stored file (app.file_object) linked to a request; the scan verdict stays on file_object
--    (Files owns it, D5; one owner per fact).
-- 6. app.request_status_history: append-only, one row per transition (ww_app SELECT and INSERT; tg_reject_update WW001).
-- 7. app.work_order.request_id and requester_contact_id gain their foreign keys (NOT VALID, then VALIDATE).
-- 8. app.file_object.scan_status CHECK gains 'pending_scan' (F26: an anonymous photo held until a scanner clears it).
-- 9. platform.resolve_intake_link (F21): the cross-tenant read of the anonymous intake. SECURITY DEFINER owned by
--    ww_owner, search_path pinned, EXECUTE to ww_app only. Returns (org_id, link_id) for a matching hash of an enabled,
--    unexpired link, or of a retired link inside its grace whose successor is enabled; nothing otherwise. ww_owner reads
--    intake_link through the narrow SELECT policy ww_owner_resolve (FORCE RLS applies to the owner as well).
-- 10. platform.resolve_request_confirm_token and platform.resolve_request_status (F32, same pattern): the confirmation
--    link and the status page carry no tenant, so a token hash (and for status the reference code) resolves to
--    (org_id, request_id) only: an unexpired confirmation token (an already used one still resolves, so the API can answer
--    "already confirmed"); for status, the reference code AND the status token of the same request, unexpired, else no
--    row, never saying which part failed. Owner SELECT policies ww_owner_resolve on request_contact (rows holding a token)
--    and work_request (anonymous requests, contact_id set).
-- Rule set requests.intake (spec section 6) and the record types work_request, request_contact, request_attachment and
-- request_status_history are seeded by SystemSeeder from system-seed.json, not here (the registration call refuses a
-- table that does not exist).

CREATE TABLE app.intake_link (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  site_id uuid NOT NULL,
  label text CHECK (char_length(label) BETWEEN 1 AND 100) NOT NULL,
  token_hash bytea CHECK (octet_length(token_hash) = 32) NOT NULL,
  status text DEFAULT 'disabled' CHECK (status IN ('disabled','enabled','expired','retired')) NOT NULL,
  expires_at timestamptz,
  scope_location_id uuid NOT NULL,
  show_site_name boolean DEFAULT false NOT NULL,
  emergency_notice text CHECK (emergency_notice IS NULL OR char_length(emergency_notice) BETWEEN 1 AND 500),
  hold_unknown_contacts boolean DEFAULT true NOT NULL,
  rate_per_ip_hour integer CHECK (rate_per_ip_hour IS NULL OR rate_per_ip_hour >= 1),
  rate_per_link_hour integer CHECK (rate_per_link_hour IS NULL OR rate_per_link_hour >= 1),
  rate_per_contact_day integer CHECK (rate_per_contact_day IS NULL OR rate_per_contact_day >= 1),
  safety_bypass_per_link_hour integer CHECK (safety_bypass_per_link_hour IS NULL OR safety_bypass_per_link_hour >= 1),
  safety_bypass_per_contact_day integer CHECK (safety_bypass_per_contact_day IS NULL OR safety_bypass_per_contact_day >= 1),
  proof_of_work boolean DEFAULT false NOT NULL,
  attachments_enabled boolean DEFAULT false NOT NULL,
  rotated_from_id uuid,
  retired_at timestamptz,
  grace_until timestamptz,
  grace_reason text CHECK (grace_reason IS NULL OR char_length(grace_reason) BETWEEN 1 AND 500),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100)
);
ALTER TABLE app.intake_link ADD CONSTRAINT pk_intake_link PRIMARY KEY (org_id, id);
ALTER TABLE app.intake_link ADD CONSTRAINT uq_intake_link_token_hash UNIQUE (token_hash);
ALTER TABLE app.intake_link ADD CONSTRAINT ck_intake_link_retired CHECK ((status = 'retired') = (retired_at IS NOT NULL));
ALTER TABLE app.intake_link ADD CONSTRAINT ck_intake_link_grace CHECK (grace_until IS NULL OR status = 'retired');
ALTER TABLE app.intake_link ADD CONSTRAINT ck_intake_link_not_self_rotated CHECK (rotated_from_id IS DISTINCT FROM id);
ALTER TABLE app.intake_link ADD CONSTRAINT fk_intake_link_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.intake_link ADD CONSTRAINT fk_intake_link_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.intake_link ADD CONSTRAINT fk_intake_link_scope_location_id FOREIGN KEY (org_id, scope_location_id) REFERENCES app.location_node (org_id, id);
ALTER TABLE app.intake_link ADD CONSTRAINT fk_intake_link_rotated_from_id FOREIGN KEY (org_id, rotated_from_id) REFERENCES app.intake_link (org_id, id);
CREATE UNIQUE INDEX ux_intake_link_rotated_from_id ON app.intake_link (org_id, rotated_from_id) WHERE rotated_from_id IS NOT NULL;
CREATE INDEX ix_intake_link_site_status ON app.intake_link (org_id, site_id, status);
CREATE INDEX ix_intake_link_scope_location_id ON app.intake_link (org_id, scope_location_id);
CREATE INDEX ix_intake_link_expiry ON app.intake_link (org_id, expires_at) WHERE status = 'enabled' AND expires_at IS NOT NULL;
ALTER TABLE app.intake_link ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.intake_link FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.intake_link AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
CREATE POLICY ww_owner_resolve ON app.intake_link AS PERMISSIVE FOR SELECT TO ww_owner USING (status IN ('enabled','retired'));
REVOKE ALL ON app.intake_link FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.intake_link TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.intake_link FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.intake_link FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.intake_link FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.intake_link FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('site_id', 'token_hash', 'rotated_from_id', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 2. intake_reviewer
CREATE TABLE app.intake_reviewer (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  link_id uuid NOT NULL,
  user_id uuid NOT NULL,
  kind text CHECK (kind IN ('designated','fallback')) NOT NULL,
  active boolean DEFAULT true NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100)
);
ALTER TABLE app.intake_reviewer ADD CONSTRAINT pk_intake_reviewer PRIMARY KEY (org_id, id);
ALTER TABLE app.intake_reviewer ADD CONSTRAINT uq_intake_reviewer UNIQUE (org_id, link_id, user_id, kind);
ALTER TABLE app.intake_reviewer ADD CONSTRAINT fk_intake_reviewer_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.intake_reviewer ADD CONSTRAINT fk_intake_reviewer_link_id FOREIGN KEY (org_id, link_id) REFERENCES app.intake_link (org_id, id);
ALTER TABLE app.intake_reviewer ADD CONSTRAINT fk_intake_reviewer_user_id FOREIGN KEY (org_id, user_id) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_intake_reviewer_user_id ON app.intake_reviewer (org_id, user_id) WHERE active;
ALTER TABLE app.intake_reviewer ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.intake_reviewer FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.intake_reviewer AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.intake_reviewer FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.intake_reviewer TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.intake_reviewer FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.intake_reviewer FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.intake_reviewer FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.intake_reviewer FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('link_id', 'user_id', 'kind', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 3. work_request
CREATE TABLE app.work_request (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  reference_code text CHECK (reference_code ~ '^[0-9A-Z]{8}$') NOT NULL,
  status text CHECK (status IN ('awaiting_confirmation','held','new','in_review','needs_information','pending_second_review','converted','declined','duplicate','spam','withdrawn')) NOT NULL,
  source text CHECK (source IN ('signed_in','staff_entered','link','qr')) NOT NULL,
  site_id uuid NOT NULL,
  location_id uuid NOT NULL,
  asset_id uuid,
  category_id uuid,
  category_form_version integer CHECK (category_form_version IS NULL OR category_form_version >= 1),
  custom_values jsonb DEFAULT '{}'::jsonb NOT NULL,
  description text CHECK (char_length(description) BETWEEN 1 AND 2000) NOT NULL,
  submitted_description text CHECK (char_length(submitted_description) BETWEEN 1 AND 2000) NOT NULL,
  suggested_urgency text DEFAULT 'normal' CHECK (suggested_urgency IN ('low','normal','urgent')) NOT NULL,
  safety_flag boolean DEFAULT false NOT NULL,
  safety_ack_at timestamptz,
  safety_ack_by uuid,
  safety_escalated_level integer DEFAULT 0 CHECK (safety_escalated_level >= 0) NOT NULL,
  requester_kind text CHECK (requester_kind IN ('user','contact')) NOT NULL,
  requester_user_id uuid,
  contact_id uuid,
  intake_link_id uuid,
  routed_team_id uuid,
  held_reason text CHECK (held_reason IS NULL OR held_reason IN ('unknown_contact')),
  duplicate_of_request_id uuid,
  duplicate_of_work_order_id uuid,
  converted_work_order_id uuid,
  declined_reason_id uuid,
  declined_reason_text text CHECK (declined_reason_text IS NULL OR char_length(declined_reason_text) BETWEEN 1 AND 1000),
  decline_proposed_by uuid,
  submission_token_hash bytea CHECK (submission_token_hash IS NULL OR octet_length(submission_token_hash) = 32),
  content_hash bytea CHECK (content_hash IS NULL OR octet_length(content_hash) = 32),
  source_ip_hash bytea CHECK (source_ip_hash IS NULL OR octet_length(source_ip_hash) BETWEEN 16 AND 64),
  user_agent_class text CHECK (user_agent_class IS NULL OR char_length(user_agent_class) BETWEEN 1 AND 40),
  submitted_at timestamptz NOT NULL,
  recorded_at timestamptz DEFAULT now() NOT NULL,
  needs_info_since timestamptz,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100)
);
ALTER TABLE app.work_request ADD CONSTRAINT pk_work_request PRIMARY KEY (org_id, id);
ALTER TABLE app.work_request ADD CONSTRAINT uq_work_request_reference_code UNIQUE (org_id, reference_code);
ALTER TABLE app.work_request ADD CONSTRAINT ck_work_request_custom_values CHECK (jsonb_typeof(custom_values) = 'object');
ALTER TABLE app.work_request ADD CONSTRAINT ck_work_request_requester CHECK ((requester_kind <> 'user' OR requester_user_id IS NOT NULL) AND (requester_kind <> 'contact' OR contact_id IS NOT NULL));
ALTER TABLE app.work_request ADD CONSTRAINT ck_work_request_anonymous_source CHECK (source NOT IN ('link','qr') OR (intake_link_id IS NOT NULL AND requester_kind = 'contact'));
ALTER TABLE app.work_request ADD CONSTRAINT ck_work_request_held CHECK (status <> 'held' OR held_reason IS NOT NULL);
ALTER TABLE app.work_request ADD CONSTRAINT ck_work_request_duplicate CHECK (status <> 'duplicate' OR num_nonnulls(duplicate_of_request_id, duplicate_of_work_order_id) = 1);
ALTER TABLE app.work_request ADD CONSTRAINT ck_work_request_not_own_duplicate CHECK (duplicate_of_request_id IS DISTINCT FROM id);
ALTER TABLE app.work_request ADD CONSTRAINT ck_work_request_converted CHECK (status <> 'converted' OR converted_work_order_id IS NOT NULL);
ALTER TABLE app.work_request ADD CONSTRAINT ck_work_request_declined CHECK (status <> 'declined' OR declined_reason_id IS NOT NULL);
ALTER TABLE app.work_request ADD CONSTRAINT ck_work_request_safety_ack CHECK ((safety_ack_at IS NULL) = (safety_ack_by IS NULL));
ALTER TABLE app.work_request ADD CONSTRAINT fk_work_request_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.work_request ADD CONSTRAINT fk_work_request_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.work_request ADD CONSTRAINT fk_work_request_location_id FOREIGN KEY (org_id, location_id) REFERENCES app.location_node (org_id, id);
ALTER TABLE app.work_request ADD CONSTRAINT fk_work_request_asset_id FOREIGN KEY (org_id, asset_id) REFERENCES app.asset (org_id, id);
ALTER TABLE app.work_request ADD CONSTRAINT fk_work_request_safety_ack_by FOREIGN KEY (org_id, safety_ack_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.work_request ADD CONSTRAINT fk_work_request_requester_user_id FOREIGN KEY (org_id, requester_user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.work_request ADD CONSTRAINT fk_work_request_intake_link_id FOREIGN KEY (org_id, intake_link_id) REFERENCES app.intake_link (org_id, id);
ALTER TABLE app.work_request ADD CONSTRAINT fk_work_request_routed_team_id FOREIGN KEY (org_id, routed_team_id) REFERENCES app.team (org_id, id);
ALTER TABLE app.work_request ADD CONSTRAINT fk_work_request_duplicate_of_request_id FOREIGN KEY (org_id, duplicate_of_request_id) REFERENCES app.work_request (org_id, id);
ALTER TABLE app.work_request ADD CONSTRAINT fk_work_request_duplicate_of_work_order_id FOREIGN KEY (org_id, duplicate_of_work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.work_request ADD CONSTRAINT fk_work_request_converted_work_order_id FOREIGN KEY (org_id, converted_work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.work_request ADD CONSTRAINT fk_work_request_declined_reason_id FOREIGN KEY (org_id, declined_reason_id) REFERENCES app.config_list_value (org_id, id);
ALTER TABLE app.work_request ADD CONSTRAINT fk_work_request_decline_proposed_by FOREIGN KEY (org_id, decline_proposed_by) REFERENCES app.app_user (org_id, id);
CREATE UNIQUE INDEX ux_work_request_converted_work_order_id ON app.work_request (org_id, converted_work_order_id) WHERE converted_work_order_id IS NOT NULL;
CREATE UNIQUE INDEX ux_work_request_submission_token_hash ON app.work_request (org_id, submission_token_hash) WHERE submission_token_hash IS NOT NULL;
CREATE INDEX ix_work_request_site_status ON app.work_request (org_id, site_id, status);
CREATE INDEX ix_work_request_status_submitted ON app.work_request (org_id, status, submitted_at);
CREATE INDEX ix_work_request_location_id ON app.work_request (org_id, location_id);
CREATE INDEX ix_work_request_asset_id ON app.work_request (org_id, asset_id) WHERE asset_id IS NOT NULL;
CREATE INDEX ix_work_request_requester_user_id ON app.work_request (org_id, requester_user_id, submitted_at DESC) WHERE requester_user_id IS NOT NULL;
CREATE INDEX ix_work_request_contact_id ON app.work_request (org_id, contact_id) WHERE contact_id IS NOT NULL;
CREATE INDEX ix_work_request_intake_link_id ON app.work_request (org_id, intake_link_id, submitted_at) WHERE intake_link_id IS NOT NULL;
CREATE INDEX ix_work_request_routed_team_id ON app.work_request (org_id, routed_team_id) WHERE routed_team_id IS NOT NULL;
CREATE INDEX ix_work_request_duplicate_of_request_id ON app.work_request (org_id, duplicate_of_request_id) WHERE duplicate_of_request_id IS NOT NULL;
CREATE INDEX ix_work_request_duplicate_of_work_order_id ON app.work_request (org_id, duplicate_of_work_order_id) WHERE duplicate_of_work_order_id IS NOT NULL;
CREATE INDEX ix_work_request_declined_reason_id ON app.work_request (org_id, declined_reason_id) WHERE declined_reason_id IS NOT NULL;
CREATE INDEX ix_work_request_safety_ack_by ON app.work_request (org_id, safety_ack_by) WHERE safety_ack_by IS NOT NULL;
CREATE INDEX ix_work_request_decline_proposed_by ON app.work_request (org_id, decline_proposed_by) WHERE decline_proposed_by IS NOT NULL;
CREATE INDEX ix_work_request_content_hash ON app.work_request (org_id, content_hash, submitted_at) WHERE content_hash IS NOT NULL;
CREATE INDEX ix_work_request_safety_open ON app.work_request (org_id, site_id) WHERE safety_flag AND safety_ack_at IS NULL;
ALTER TABLE app.work_request ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.work_request FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.work_request AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.work_request FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.work_request TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.work_request FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.work_request FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.work_request FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_request FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('created_at', 'created_by');

-- ---------------------------------------------------------------- 4. request_contact
CREATE TABLE app.request_contact (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  request_id uuid NOT NULL,
  contact_name text CHECK (char_length(contact_name) BETWEEN 1 AND 100) NOT NULL,
  contact_email text CHECK (char_length(contact_email) BETWEEN 3 AND 254) NOT NULL,
  contact_phone text CHECK (contact_phone IS NULL OR char_length(contact_phone) BETWEEN 1 AND 40),
  email_verified_at timestamptz,
  confirm_token_hash bytea CHECK (confirm_token_hash IS NULL OR octet_length(confirm_token_hash) = 32),
  confirm_token_expires_at timestamptz,
  status_token_hash bytea CHECK (status_token_hash IS NULL OR octet_length(status_token_hash) = 32),
  status_token_expires_at timestamptz,
  notice_count_today integer DEFAULT 0 CHECK (notice_count_today >= 0) NOT NULL,
  notice_count_on date,
  unsubscribed_at timestamptz,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100)
);
ALTER TABLE app.request_contact ADD CONSTRAINT pk_request_contact PRIMARY KEY (org_id, id);
ALTER TABLE app.request_contact ADD CONSTRAINT uq_request_contact_request UNIQUE (org_id, request_id);
ALTER TABLE app.request_contact ADD CONSTRAINT uq_request_contact_owner UNIQUE (org_id, id, request_id);
ALTER TABLE app.request_contact ADD CONSTRAINT ck_request_contact_email CHECK (contact_email = lower(contact_email) AND contact_email ~ '^[^@\s]+@[^@\s]+$');
ALTER TABLE app.request_contact ADD CONSTRAINT ck_request_contact_confirm_token CHECK ((confirm_token_hash IS NULL) = (confirm_token_expires_at IS NULL));
ALTER TABLE app.request_contact ADD CONSTRAINT ck_request_contact_status_token CHECK (status_token_hash IS NOT NULL OR status_token_expires_at IS NULL);
ALTER TABLE app.request_contact ADD CONSTRAINT fk_request_contact_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.request_contact ADD CONSTRAINT fk_request_contact_request_id FOREIGN KEY (org_id, request_id) REFERENCES app.work_request (org_id, id);
CREATE UNIQUE INDEX ux_request_contact_confirm_token_hash ON app.request_contact (org_id, confirm_token_hash) WHERE confirm_token_hash IS NOT NULL;
CREATE UNIQUE INDEX ux_request_contact_status_token_hash ON app.request_contact (org_id, status_token_hash) WHERE status_token_hash IS NOT NULL;
CREATE INDEX ix_request_contact_email ON app.request_contact (org_id, contact_email);
ALTER TABLE app.request_contact ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.request_contact FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.request_contact AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.request_contact FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.request_contact TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.request_contact FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.request_contact FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.request_contact FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.request_contact FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('request_id', 'created_at', 'created_by');

-- the request's contact is its own (org_id, contact_id, id) -> (org_id, id, request_id); checked at commit, so the request and
-- its contact insert in one transaction, the request first
ALTER TABLE app.work_request ADD CONSTRAINT fk_work_request_contact_id FOREIGN KEY (org_id, contact_id, id) REFERENCES app.request_contact (org_id, id, request_id) DEFERRABLE INITIALLY DEFERRED;

-- ---------------------------------------------------------------- 5. request_attachment
CREATE TABLE app.request_attachment (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  request_id uuid NOT NULL,
  file_id uuid NOT NULL,
  sniffed_type text CHECK (char_length(sniffed_type) BETWEEN 1 AND 127) NOT NULL,
  size_bytes bigint CHECK (size_bytes >= 0) NOT NULL,
  ordinal integer CHECK (ordinal >= 1) NOT NULL,
  added_by_kind text CHECK (added_by_kind IN ('contact','user')) NOT NULL,
  added_by_user_id uuid,
  exif_stripped boolean DEFAULT false NOT NULL,
  linked_work_order_id uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100)
);
ALTER TABLE app.request_attachment ADD CONSTRAINT pk_request_attachment PRIMARY KEY (org_id, id);
ALTER TABLE app.request_attachment ADD CONSTRAINT ck_request_attachment_user CHECK (added_by_kind <> 'user' OR added_by_user_id IS NOT NULL);
ALTER TABLE app.request_attachment ADD CONSTRAINT fk_request_attachment_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.request_attachment ADD CONSTRAINT fk_request_attachment_request_id FOREIGN KEY (org_id, request_id) REFERENCES app.work_request (org_id, id);
ALTER TABLE app.request_attachment ADD CONSTRAINT fk_request_attachment_file_id FOREIGN KEY (org_id, file_id) REFERENCES app.file_object (org_id, id);
ALTER TABLE app.request_attachment ADD CONSTRAINT fk_request_attachment_added_by_user_id FOREIGN KEY (org_id, added_by_user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.request_attachment ADD CONSTRAINT fk_request_attachment_linked_work_order_id FOREIGN KEY (org_id, linked_work_order_id) REFERENCES app.work_order (org_id, id);
CREATE UNIQUE INDEX ux_request_attachment_ordinal ON app.request_attachment (org_id, request_id, ordinal) WHERE linked_work_order_id IS NULL;
CREATE UNIQUE INDEX ux_request_attachment_file ON app.request_attachment (org_id, request_id, file_id) WHERE linked_work_order_id IS NULL;
CREATE INDEX ix_request_attachment_file_id ON app.request_attachment (org_id, file_id);
CREATE INDEX ix_request_attachment_added_by_user_id ON app.request_attachment (org_id, added_by_user_id) WHERE added_by_user_id IS NOT NULL;
CREATE INDEX ix_request_attachment_linked_work_order_id ON app.request_attachment (org_id, linked_work_order_id) WHERE linked_work_order_id IS NOT NULL;
ALTER TABLE app.request_attachment ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.request_attachment FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.request_attachment AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.request_attachment FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.request_attachment TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.request_attachment FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.request_attachment FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.request_attachment FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.request_attachment FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('request_id', 'file_id', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 6. request_status_history (append-only)
CREATE TABLE app.request_status_history (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  request_id uuid NOT NULL,
  from_status text CHECK (from_status IS NULL OR from_status IN ('awaiting_confirmation','held','new','in_review','needs_information','pending_second_review','converted','declined','duplicate','spam','withdrawn')),
  to_status text CHECK (to_status IN ('awaiting_confirmation','held','new','in_review','needs_information','pending_second_review','converted','declined','duplicate','spam','withdrawn')) NOT NULL,
  transition text CHECK (transition IN ('submit_public','submit_signed_in','submit_staff','confirm','release_held','discard_held','start_review','ask_information','provide_information','decline','propose_decline_safety','confirm_decline_safety','reject_decline_safety','convert','mark_duplicate','unmerge','mark_spam','restore_spam','withdraw','expire_unconfirmed','reopen')) NOT NULL,
  actor_kind text CHECK (actor_kind IN ('user','contact','system')) NOT NULL,
  actor_user_id uuid,
  reason text CHECK (reason IS NULL OR char_length(reason) BETWEEN 1 AND 1000),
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
ALTER TABLE app.request_status_history ADD CONSTRAINT pk_request_status_history PRIMARY KEY (org_id, id);
ALTER TABLE app.request_status_history ADD CONSTRAINT ck_request_status_history_user_actor CHECK (actor_kind <> 'user' OR actor_user_id IS NOT NULL);
ALTER TABLE app.request_status_history ADD CONSTRAINT ck_request_status_history_change CHECK (from_status IS DISTINCT FROM to_status);
ALTER TABLE app.request_status_history ADD CONSTRAINT fk_request_status_history_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.request_status_history ADD CONSTRAINT fk_request_status_history_request_id FOREIGN KEY (org_id, request_id) REFERENCES app.work_request (org_id, id);
ALTER TABLE app.request_status_history ADD CONSTRAINT fk_request_status_history_actor_user_id FOREIGN KEY (org_id, actor_user_id) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_request_status_history_request ON app.request_status_history (org_id, request_id, recorded_at DESC);
CREATE INDEX ix_request_status_history_actor_user_id ON app.request_status_history (org_id, actor_user_id) WHERE actor_user_id IS NOT NULL;
ALTER TABLE app.request_status_history ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.request_status_history FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.request_status_history AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.request_status_history FROM PUBLIC;
GRANT SELECT, INSERT ON app.request_status_history TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.request_status_history FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.request_status_history FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.request_status_history FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.request_status_history FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('request_id');
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.request_status_history FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();

-- ---------------------------------------------------------------- freeze triggers
-- spec 4.2 item 3: the submitted snapshot never changes; a terminal request changes only by an allowed transition out of
-- it (duplicate -> new: unmerge T16; spam -> new: restore T18; declined -> in_review: reopen T21) or, staying terminal, in
-- its link columns (duplicate targets) with row_version, updated_at and updated_by. WW001 for every role.
CREATE FUNCTION app.tg_request_snapshot_freeze() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  snapshot text[] := ARRAY['submitted_description','submitted_at','reference_code','source','contact_id','intake_link_id'];
  link_cols text[] := ARRAY['duplicate_of_request_id','duplicate_of_work_order_id','row_version','updated_at','updated_by'];
  c text;
BEGIN
  FOREACH c IN ARRAY snapshot LOOP
    IF to_jsonb(NEW) -> c IS DISTINCT FROM to_jsonb(OLD) -> c THEN
      RAISE EXCEPTION 'column % of a request is the submitted snapshot and never changes', c USING ERRCODE = 'WW001';
    END IF;
  END LOOP;
  IF OLD.status IN ('converted','declined','duplicate','withdrawn','spam') THEN
    IF NEW.status = OLD.status THEN
      IF (to_jsonb(NEW) - link_cols) IS DISTINCT FROM (to_jsonb(OLD) - link_cols) THEN
        RAISE EXCEPTION 'request % is %; only its link columns may change', OLD.reference_code, OLD.status USING ERRCODE = 'WW001';
      END IF;
    ELSIF NOT ((OLD.status = 'duplicate' AND NEW.status = 'new') OR (OLD.status = 'spam' AND NEW.status = 'new')
               OR (OLD.status = 'declined' AND NEW.status = 'in_review')) THEN
      RAISE EXCEPTION 'request % is % and cannot move to %', OLD.reference_code, OLD.status, NEW.status USING ERRCODE = 'WW001';
    END IF;
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_request_snapshot_freeze BEFORE UPDATE ON app.work_request
  FOR EACH ROW EXECUTE FUNCTION app.tg_request_snapshot_freeze();

-- L4: a retired link is terminal: it stays retired and only its grace (and the row bookkeeping) may change. WW001.
CREATE FUNCTION app.tg_intake_link_retired_freeze() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE grace_cols text[] := ARRAY['grace_until','grace_reason','row_version','updated_at','updated_by'];
BEGIN
  IF OLD.status = 'retired' AND (to_jsonb(NEW) - grace_cols) IS DISTINCT FROM (to_jsonb(OLD) - grace_cols) THEN
    RAISE EXCEPTION 'a retired intake link cannot change; only its grace may be adjusted' USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_intake_link_retired_freeze BEFORE UPDATE ON app.intake_link
  FOR EACH ROW EXECUTE FUNCTION app.tg_intake_link_retired_freeze();

-- ---------------------------------------------------------------- 7. work_order foreign keys (additive)
ALTER TABLE app.work_order ADD CONSTRAINT fk_work_order_request_id FOREIGN KEY (org_id, request_id) REFERENCES app.work_request (org_id, id) NOT VALID;
ALTER TABLE app.work_order VALIDATE CONSTRAINT fk_work_order_request_id;
ALTER TABLE app.work_order ADD CONSTRAINT fk_work_order_requester_contact_id FOREIGN KEY (org_id, requester_contact_id) REFERENCES app.request_contact (org_id, id) NOT VALID;
ALTER TABLE app.work_order VALIDATE CONSTRAINT fk_work_order_requester_contact_id;
CREATE INDEX ix_work_order_requester_contact_id ON app.work_order (org_id, requester_contact_id) WHERE requester_contact_id IS NOT NULL;

-- ---------------------------------------------------------------- 8. file_object scan status (F26)
ALTER TABLE app.file_object DROP CONSTRAINT file_object_scan_status_check;
ALTER TABLE app.file_object ADD CONSTRAINT file_object_scan_status_check CHECK (scan_status IN (
  'not_scanned','clean','infected','error',
  'pending_scan'));

-- ---------------------------------------------------------------- 9. anonymous tenant resolution (F21)
-- The only cross-tenant read of the public intake: the hash of a link token -> (org_id, link_id), for an enabled link that
-- has not passed its expiry, or for a retired link inside its grace whose successor (the rotation's new link) is enabled.
-- Disabled, expired, retired-without-grace and unknown hashes return no row. Nothing else of the link is disclosed.
CREATE FUNCTION platform.resolve_intake_link(p_hash bytea) RETURNS TABLE (org_id uuid, link_id uuid)
  LANGUAGE sql STABLE STRICT SECURITY DEFINER SET search_path = pg_catalog, app AS $$
  SELECT l.org_id, l.id
  FROM app.intake_link l
  WHERE l.token_hash = p_hash
    AND ((l.status = 'enabled' AND (l.expires_at IS NULL OR l.expires_at > now()))
      OR (l.status = 'retired' AND l.grace_until > now()
          AND EXISTS (SELECT 1 FROM app.intake_link n
                      WHERE n.org_id = l.org_id AND n.rotated_from_id = l.id AND n.status = 'enabled'
                        AND (n.expires_at IS NULL OR n.expires_at > now()))))
  LIMIT 1
$$;
REVOKE ALL ON FUNCTION platform.resolve_intake_link(bytea) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION platform.resolve_intake_link(bytea) TO ww_app;

-- ---------------------------------------------------------------- 10. confirmation and status resolution (F32)
CREATE POLICY ww_owner_resolve ON app.request_contact AS PERMISSIVE FOR SELECT TO ww_owner USING (confirm_token_hash IS NOT NULL OR status_token_hash IS NOT NULL);
CREATE POLICY ww_owner_resolve ON app.work_request AS PERMISSIVE FOR SELECT TO ww_owner USING (contact_id IS NOT NULL);

-- the confirmation link: the hash of an unexpired confirmation token -> (org_id, request_id); a used token still resolves
-- while unexpired (the API answers "already confirmed" and creates nothing)
CREATE FUNCTION platform.resolve_request_confirm_token(p_hash bytea) RETURNS TABLE (org_id uuid, request_id uuid)
  LANGUAGE sql STABLE STRICT SECURITY DEFINER SET search_path = pg_catalog, app AS $$
  SELECT c.org_id, c.request_id
  FROM app.request_contact c
  WHERE c.confirm_token_hash = p_hash AND c.confirm_token_expires_at > now()
  LIMIT 1
$$;
REVOKE ALL ON FUNCTION platform.resolve_request_confirm_token(bytea) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION platform.resolve_request_confirm_token(bytea) TO ww_app;

-- the status page: the reference code (display hyphen and case ignored) AND the hash of the status token, both of the same
-- request, the token unexpired (null expiry = the request is still open) -> (org_id, request_id); otherwise no row
CREATE FUNCTION platform.resolve_request_status(p_code text, p_hash bytea) RETURNS TABLE (org_id uuid, request_id uuid)
  LANGUAGE sql STABLE STRICT SECURITY DEFINER SET search_path = pg_catalog, app AS $$
  SELECT r.org_id, r.id
  FROM app.request_contact c
  JOIN app.work_request r ON r.org_id = c.org_id AND r.id = c.request_id AND r.contact_id = c.id
  WHERE c.status_token_hash = p_hash
    AND (c.status_token_expires_at IS NULL OR c.status_token_expires_at > now())
    AND r.reference_code = upper(replace(p_code, '-', ''))
  LIMIT 1
$$;
REVOKE ALL ON FUNCTION platform.resolve_request_status(text, bytea) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION platform.resolve_request_status(text, bytea) TO ww_app;
