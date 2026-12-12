-- M203 (Run 8 round R4a, push channel: MR8-20, PLT-27-R8, MOB-14; Run 8 Architecture Addendum sections 3.2, 3.3, 3.5,
-- 5.7 as amended by R8-15 (M203 = the push channel migration), rulings D17, D35, D36, R8-45, R8-47; register K8-43,
-- K8-44, K8-46). Additive only: M001-M074 and M200-M202/M204 are not edited. The number M203 is kept although M204
-- landed first (K8-43): EF applies any migration absent from the history, so a run database already at M204 takes M203
-- without a history-order failure (Run8/M203OrderTests proves it on a scratch database).
-- Every NEW table: composite primary key (org_id, id), UUIDv7 id, every foreign key carries org_id, RLS ENABLE + FORCE
-- with ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE grant, tg_bump_row_version, tg_reject_truncate,
-- tg_immutable_keys (WW003), an index on every foreign key.
-- 1. app.push_registration (operational, D35): one device push token per (device, provider) at a time. token_enc is
--    the provider token as Data Protection ciphertext (bytea, the house *_enc convention; never plaintext, never
--    logged). At most one LIVE (not invalidated) registration per organization, device and provider
--    (uq_push_registration_live). Invalidation (unregister, provider InvalidToken, device revoke) sets invalid_at and
--    is final (WW001); it never deletes. No tg_reject_delete and no DELETE grant to ww_app: rows leave only through
--    the SECURITY DEFINER app.purge_push_registrations, 90 days after invalidation by default (R8-47; the window is a
--    PARAMETER from rule data at the call site, never a literal here). Excluded whole from the tenant export (D36).
-- 2. app.push_provider_setting (retained, D35; credential excluded from the export, D36): versioned by supersede. Each
--    row is one version: proposed by one person, in force once approved (approved_at set) and not superseded. A version
--    that ENABLES push must be approved by a second person (ck_push_provider_setting_second_person; Addendum 3.4:
--    "push-settings changes need a second person to enable"); a disabling version may be approved by its proposer.
--    One version in force and at most one pending proposal per organization. quiet_hours_respected is fixed true
--    (CHECK). payload_mode minimal | wo_number (D17), default minimal; badge_count_enabled default false (R8-45);
--    enabled default false. A CascadingWave-held relay (cw_relay) is enabled only with the hosted exception
--    acknowledged (PLT-04/PLT-07); a live provider other than fake is enabled only with a credential. Approval, supersede
--    and acknowledgement stamps are write-once (WW001); the setting values of a version never change (WW003).
-- 3. The 'push' channel is added to the FIVE channel CHECKs (K8-44; the M031/M072 drop-and-add pattern, same names):
--    app.notification_template.channel, app.notification_preference.channels, app.outbox_message.channel,
--    app.delivery_log_entry.channel (M007) and platform.notification_type.default_channels (M002). No value removed.
-- 4. Claim-send-record (K8-46): no new status or outcome value is needed (Accepted -> outbox 'sent' + log 'sent';
--    InvalidToken / Rejected -> 'dead' + log 'failed' with the reason; RetryLater -> 'retrying'; quiet hours -> log
--    'deferred'). The database makes the one ruled invariant a fact: a PUSH outbox row that reached 'sent' (the
--    provider accepted it) never changes status again (tg_outbox_message_push_sent_final, WW001), so no reclaim path can
--    resend an accepted push. In-app and email rows are untouched by the trigger.
-- 5. app.outbox_message.push_number (nullable, additive): the work order NUMBER a push carries when the organization's
--    payload_mode is wo_number (D17), held in its own column instead of the lease column; NULL on every in-app and email
--    row (ck_outbox_message_push_number) and 1..40 characters when set. Existing rows are NULL and unaffected.
-- Locks: two new, empty tables. Each CHECK swap takes a brief ACCESS EXCLUSIVE lock; the new CHECK is added NOT VALID
-- and validated separately (SHARE UPDATE EXCLUSIVE scan of notification_template, notification_preference,
-- outbox_message, delivery_log_entry and platform.notification_type). One new trigger on app.outbox_message.

-- ---------------------------------------------------------------- 1. push_registration
CREATE TABLE app.push_registration (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  user_id uuid NOT NULL,
  device_id uuid NOT NULL,
  provider text CHECK (provider IN ('fake','expo','fcm_apns','cw_relay')) NOT NULL,
  token_enc bytea CHECK (octet_length(token_enc) BETWEEN 16 AND 4096) NOT NULL,
  platform text CHECK (platform IN ('ios','android','web')) NOT NULL,
  registered_at timestamptz DEFAULT now() NOT NULL,
  last_ok_at timestamptz,
  invalid_at timestamptz,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.push_registration ADD CONSTRAINT pk_push_registration PRIMARY KEY (org_id, id);
ALTER TABLE app.push_registration ADD CONSTRAINT ck_push_registration_times CHECK (
  (last_ok_at IS NULL OR last_ok_at >= registered_at) AND (invalid_at IS NULL OR invalid_at >= registered_at));
ALTER TABLE app.push_registration ADD CONSTRAINT fk_push_registration_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.push_registration ADD CONSTRAINT fk_push_registration_user FOREIGN KEY (org_id, user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.push_registration ADD CONSTRAINT fk_push_registration_device FOREIGN KEY (org_id, device_id) REFERENCES app.mobile_device (org_id, id);
-- at most one LIVE registration per device and provider; a re-registration invalidates the old row first (history stays)
CREATE UNIQUE INDEX uq_push_registration_live ON app.push_registration (org_id, device_id, provider) WHERE invalid_at IS NULL;
CREATE INDEX ix_push_registration_user ON app.push_registration (org_id, user_id) WHERE invalid_at IS NULL;
CREATE INDEX ix_push_registration_device ON app.push_registration (org_id, device_id);
-- the purge scans by invalidation time
CREATE INDEX ix_push_registration_purge ON app.push_registration (invalid_at) WHERE invalid_at IS NOT NULL;
ALTER TABLE app.push_registration ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.push_registration FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.push_registration AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
-- the purge function (below) runs as the owner; FORCE RLS binds the owner too, so its reach is limited to INVALIDATED
-- rows of the calling organization (a live registration is never purgeable); it writes nothing through this policy
CREATE POLICY ww_owner_registration_purge ON app.push_registration AS PERMISSIVE FOR ALL TO ww_owner
  USING (invalid_at IS NOT NULL AND org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (false);
REVOKE ALL ON app.push_registration FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.push_registration TO ww_app;
-- an invalidation is final: a dead token is never revived (register again instead). Fires first (name order).
CREATE FUNCTION app.tg_push_registration_rules() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.invalid_at IS NOT NULL AND NEW.invalid_at IS DISTINCT FROM OLD.invalid_at THEN
    RAISE EXCEPTION 'push registration %: an invalidation is final', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_push_registration_invalid_final';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_push_registration_rules BEFORE UPDATE ON app.push_registration
  FOR EACH ROW EXECUTE FUNCTION app.tg_push_registration_rules();
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.push_registration FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.push_registration FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.push_registration FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'user_id', 'device_id', 'provider', 'token_enc', 'platform', 'registered_at', 'created_at', 'created_by');

-- the purge: SECURITY DEFINER owned by ww_owner, search_path pinned with pg_temp LAST (the M067 form; otherwise pg_temp
-- is searched first for relations), in the M200 token purge shape. retention_days comes
-- from rule data at the call site (PushRegistrationPurgeJob; default 90, R8-47); no retention literal lives here. The
-- DELETE names the CALLER's organization (app.org_id of the calling tenant transaction; review fix R1a-1 precedent):
-- with no tenant context it deletes nothing, and one organization's purge never reaches another's rows.
CREATE FUNCTION app.purge_push_registrations(p_retention_days integer) RETURNS integer
  LANGUAGE sql SECURITY DEFINER SET search_path = pg_catalog, app, pg_temp AS $$
  WITH gone AS (
    DELETE FROM app.push_registration r
    WHERE r.org_id = NULLIF(current_setting('app.org_id', true), '')::uuid
      AND r.invalid_at IS NOT NULL
      AND r.invalid_at < now() - make_interval(days => GREATEST(p_retention_days, 1))
    RETURNING 1)
  SELECT count(*)::integer FROM gone
$$;
REVOKE ALL ON FUNCTION app.purge_push_registrations(integer) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION app.purge_push_registrations(integer) TO ww_app;

-- ---------------------------------------------------------------- 2. push_provider_setting
CREATE TABLE app.push_provider_setting (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  version integer CHECK (version >= 1) NOT NULL,
  provider text CHECK (provider IN ('fake','expo','fcm_apns','cw_relay')) NOT NULL,
  credential_enc bytea CHECK (credential_enc IS NULL OR octet_length(credential_enc) BETWEEN 16 AND 16384),
  payload_mode text CHECK (payload_mode IN ('minimal','wo_number')) DEFAULT 'minimal' NOT NULL,
  enabled boolean DEFAULT false NOT NULL,
  quiet_hours_respected boolean DEFAULT true CHECK (quiet_hours_respected) NOT NULL,
  badge_count_enabled boolean DEFAULT false NOT NULL,
  hosted_exception_acknowledged_by uuid,
  hosted_exception_acknowledged_at timestamptz,
  proposed_by uuid NOT NULL,
  proposed_at timestamptz DEFAULT now() NOT NULL,
  approved_by uuid,
  approved_at timestamptz,
  superseded_at timestamptz,
  superseded_by uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.push_provider_setting ADD CONSTRAINT pk_push_provider_setting PRIMARY KEY (org_id, id);
ALTER TABLE app.push_provider_setting ADD CONSTRAINT uq_push_provider_setting_version UNIQUE (org_id, version);
-- stamps travel in pairs
ALTER TABLE app.push_provider_setting ADD CONSTRAINT ck_push_provider_setting_stamps CHECK (
  (approved_at IS NULL) = (approved_by IS NULL)
  AND (superseded_at IS NULL) = (superseded_by IS NULL)
  AND (hosted_exception_acknowledged_at IS NULL) = (hosted_exception_acknowledged_by IS NULL));
-- enabling push needs a SECOND person: an enabling version is approved by someone other than its proposer
ALTER TABLE app.push_provider_setting ADD CONSTRAINT ck_push_provider_setting_second_person CHECK (
  approved_by IS NULL OR NOT enabled OR approved_by <> proposed_by);
-- the CascadingWave-held relay is enabled only with the documented hosted exception acknowledged (PLT-04, PLT-07)
ALTER TABLE app.push_provider_setting ADD CONSTRAINT ck_push_provider_setting_hosted_exception CHECK (
  NOT enabled OR provider <> 'cw_relay' OR hosted_exception_acknowledged_at IS NOT NULL);
-- a live provider is enabled only with its credential; the in-process fake needs none
ALTER TABLE app.push_provider_setting ADD CONSTRAINT ck_push_provider_setting_credential CHECK (
  NOT enabled OR provider = 'fake' OR credential_enc IS NOT NULL);
ALTER TABLE app.push_provider_setting ADD CONSTRAINT ck_push_provider_setting_times CHECK (
  (approved_at IS NULL OR approved_at >= proposed_at) AND (superseded_at IS NULL OR superseded_at >= proposed_at));
ALTER TABLE app.push_provider_setting ADD CONSTRAINT fk_push_provider_setting_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.push_provider_setting ADD CONSTRAINT fk_push_provider_setting_proposed_by FOREIGN KEY (org_id, proposed_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.push_provider_setting ADD CONSTRAINT fk_push_provider_setting_approved_by FOREIGN KEY (org_id, approved_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.push_provider_setting ADD CONSTRAINT fk_push_provider_setting_superseded_by FOREIGN KEY (org_id, superseded_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.push_provider_setting ADD CONSTRAINT fk_push_provider_setting_ack_by FOREIGN KEY (org_id, hosted_exception_acknowledged_by) REFERENCES app.app_user (org_id, id);
-- one version IN FORCE (approved, not superseded) and at most one PENDING proposal per organization
CREATE UNIQUE INDEX uq_push_provider_setting_in_force ON app.push_provider_setting (org_id) WHERE approved_at IS NOT NULL AND superseded_at IS NULL;
CREATE UNIQUE INDEX uq_push_provider_setting_pending ON app.push_provider_setting (org_id) WHERE approved_at IS NULL AND superseded_at IS NULL;
CREATE INDEX ix_push_provider_setting_proposed_by ON app.push_provider_setting (org_id, proposed_by);
CREATE INDEX ix_push_provider_setting_approved_by ON app.push_provider_setting (org_id, approved_by) WHERE approved_by IS NOT NULL;
CREATE INDEX ix_push_provider_setting_superseded_by ON app.push_provider_setting (org_id, superseded_by) WHERE superseded_by IS NOT NULL;
CREATE INDEX ix_push_provider_setting_ack_by ON app.push_provider_setting (org_id, hosted_exception_acknowledged_by) WHERE hosted_exception_acknowledged_by IS NOT NULL;
ALTER TABLE app.push_provider_setting ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.push_provider_setting FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.push_provider_setting AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.push_provider_setting FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.push_provider_setting TO ww_app;
-- approval, supersede and acknowledgement are written once and never withdrawn or rewritten. Fires first (name order).
CREATE FUNCTION app.tg_push_provider_setting_rules() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.approved_at IS NOT NULL AND (NEW.approved_at, NEW.approved_by) IS DISTINCT FROM (OLD.approved_at, OLD.approved_by) THEN
    RAISE EXCEPTION 'push provider setting %: an approval is final', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_push_provider_setting_approval_final';
  END IF;
  IF OLD.superseded_at IS NOT NULL AND (NEW.superseded_at, NEW.superseded_by) IS DISTINCT FROM (OLD.superseded_at, OLD.superseded_by) THEN
    RAISE EXCEPTION 'push provider setting %: a superseded version stays superseded', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_push_provider_setting_superseded_final';
  END IF;
  IF OLD.hosted_exception_acknowledged_at IS NOT NULL
     AND (NEW.hosted_exception_acknowledged_at, NEW.hosted_exception_acknowledged_by) IS DISTINCT FROM (OLD.hosted_exception_acknowledged_at, OLD.hosted_exception_acknowledged_by) THEN
    RAISE EXCEPTION 'push provider setting %: a hosted exception acknowledgement is final', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_push_provider_setting_ack_final';
  END IF;
  -- a superseded proposal is never approved afterwards
  IF OLD.superseded_at IS NOT NULL AND OLD.approved_at IS NULL AND NEW.approved_at IS NOT NULL THEN
    RAISE EXCEPTION 'push provider setting %: a superseded proposal cannot be approved', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_push_provider_setting_superseded_final';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_push_provider_setting_rules BEFORE UPDATE ON app.push_provider_setting
  FOR EACH ROW EXECUTE FUNCTION app.tg_push_provider_setting_rules();
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.push_provider_setting FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.push_provider_setting FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.push_provider_setting FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.push_provider_setting FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'version', 'provider', 'credential_enc', 'payload_mode', 'enabled', 'quiet_hours_respected', 'badge_count_enabled',
  'proposed_by', 'proposed_at', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 3. the 'push' channel in the five channel CHECKs (K8-44)
-- each M002/M007 CHECK is an inline column constraint with the PostgreSQL default name <table>_<column>_check; it is
-- dropped and re-added under the SAME name with 'push' added (M031/M072 pattern). Existing rows already satisfy it.
ALTER TABLE app.notification_template DROP CONSTRAINT notification_template_channel_check;
ALTER TABLE app.notification_template ADD CONSTRAINT notification_template_channel_check
  CHECK (channel IN ('in_app','email','push')) NOT VALID;
ALTER TABLE app.notification_template VALIDATE CONSTRAINT notification_template_channel_check;

ALTER TABLE app.notification_preference DROP CONSTRAINT notification_preference_channels_check;
ALTER TABLE app.notification_preference ADD CONSTRAINT notification_preference_channels_check
  CHECK (channels <@ ARRAY['in_app','email','push']::text[]) NOT VALID;
ALTER TABLE app.notification_preference VALIDATE CONSTRAINT notification_preference_channels_check;

ALTER TABLE app.outbox_message DROP CONSTRAINT outbox_message_channel_check;
ALTER TABLE app.outbox_message ADD CONSTRAINT outbox_message_channel_check
  CHECK (channel IN ('in_app','email','push')) NOT VALID;
ALTER TABLE app.outbox_message VALIDATE CONSTRAINT outbox_message_channel_check;

ALTER TABLE app.delivery_log_entry DROP CONSTRAINT delivery_log_entry_channel_check;
ALTER TABLE app.delivery_log_entry ADD CONSTRAINT delivery_log_entry_channel_check
  CHECK (channel IN ('in_app','email','push')) NOT VALID;
ALTER TABLE app.delivery_log_entry VALIDATE CONSTRAINT delivery_log_entry_channel_check;

ALTER TABLE platform.notification_type DROP CONSTRAINT notification_type_default_channels_check;
ALTER TABLE platform.notification_type ADD CONSTRAINT notification_type_default_channels_check
  CHECK (default_channels <@ ARRAY['in_app','email','push']::text[] AND cardinality(default_channels) >= 1) NOT VALID;
ALTER TABLE platform.notification_type VALIDATE CONSTRAINT notification_type_default_channels_check;

-- ---------------------------------------------------------------- 4. claim-send-record: an accepted push is final (K8-46)
-- the outbox lease reclaim is at-least-once, which push cannot carry (Run 3 CR-7): once a push row is 'sent' (the
-- provider answered Accepted) its status never changes again, for any role, so no reclaim or retry path resends it
CREATE FUNCTION app.tg_outbox_message_push_sent_final() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.channel = 'push' AND OLD.status = 'sent' AND NEW.status IS DISTINCT FROM OLD.status THEN
    RAISE EXCEPTION 'outbox message %: an accepted push is never sent again', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_outbox_message_push_sent_final';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_outbox_message_push_sent_final BEFORE UPDATE ON app.outbox_message
  FOR EACH ROW EXECUTE FUNCTION app.tg_outbox_message_push_sent_final();

-- ---------------------------------------------------------------- 5. outbox_message.push_number (D17 wo_number payload)
-- a nullable column without a default: no table rewrite; the CHECK is added NOT VALID and validated separately
ALTER TABLE app.outbox_message ADD COLUMN push_number text;
ALTER TABLE app.outbox_message ADD CONSTRAINT ck_outbox_message_push_number CHECK (
  push_number IS NULL OR (channel = 'push' AND char_length(push_number) BETWEEN 1 AND 40)) NOT VALID;
ALTER TABLE app.outbox_message VALIDATE CONSTRAINT ck_outbox_message_push_number;
