-- M027 (Run 2, C-01 SAML 2.0 sign-in, PLT-14; Identity addendum sections 2.1 and 2.4): what SAML sign-in needs. Additive
-- only. Numbering by the Gate 3 ruling F3 (M026 passkey, M027 SAML, M028 custody); the addendum also lists passkeys under
-- M027, which by F3 are M026.
-- 1. app.identity_provider: five SAML-only columns (IdP signing certificates as PEM, the NameID format requested, the
--    metadata XML as pasted up to 512 KB, the allowed clock skew 0 to 300 seconds with default 120, and whether
--    AuthnRequests are signed, default off). ck_identity_provider_saml_fields requires the certificates, the NameID format
--    and the single sign-on URL (authorization_endpoint) when protocol = 'saml2'. The existing
--    ck_identity_provider_oidc_endpoints already applies only to oidc rows (protocol <> 'oidc' OR ...), so it is not
--    changed. client_id (SP entityID) and client_secret_enc (a protected placeholder, or the SP signing key when request
--    signing is on) stay NOT NULL for both protocols. Existing rows are oidc: the new columns are null or take their
--    defaults and nothing changes for them.
-- 2. app.saml_assertion_seen: replay and request tracking. One row per assertion ID and per AuthnRequest ID consumed at the
--    assertion consumer service; uq_saml_assertion_seen (org_id, identity_provider_id, kind, value) makes a second use a
--    unique violation (replay refused, RelayState single-use). Tenant-owned, RLS ENABLE + FORCE with ww_tenant_isolation.
--    DELETE BY DESIGN: this is a technical table holding no personal data and no business or audit meaning (no retention
--    class, no audit entry); the organization job cycle purges rows after expires_at, so ww_app holds SELECT, INSERT and
--    DELETE. No UPDATE: a row is never changed (no grant, and tg_reject_update stops the owner as well).
ALTER TABLE app.identity_provider ADD COLUMN saml_idp_certificates text CHECK (saml_idp_certificates IS NULL OR char_length(saml_idp_certificates) BETWEEN 1 AND 65536);
ALTER TABLE app.identity_provider ADD COLUMN saml_name_id_format text CHECK (saml_name_id_format IS NULL OR char_length(saml_name_id_format) BETWEEN 1 AND 256);
ALTER TABLE app.identity_provider ADD COLUMN saml_metadata_xml text CHECK (saml_metadata_xml IS NULL OR char_length(saml_metadata_xml) <= 524288);
ALTER TABLE app.identity_provider ADD COLUMN saml_clock_skew_seconds integer DEFAULT 120 CHECK (saml_clock_skew_seconds BETWEEN 0 AND 300) NOT NULL;
ALTER TABLE app.identity_provider ADD COLUMN saml_sign_authn_requests boolean DEFAULT false NOT NULL;
ALTER TABLE app.identity_provider ADD CONSTRAINT ck_identity_provider_saml_fields CHECK (protocol <> 'saml2' OR (saml_idp_certificates IS NOT NULL AND saml_name_id_format IS NOT NULL AND authorization_endpoint IS NOT NULL));

CREATE TABLE app.saml_assertion_seen (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  identity_provider_id uuid NOT NULL,
  kind text CHECK (kind IN ('assertion','request')) NOT NULL,
  value text CHECK (char_length(value) BETWEEN 1 AND 256) NOT NULL,
  expires_at timestamptz NOT NULL,
  seen_at timestamptz NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.saml_assertion_seen ADD CONSTRAINT pk_saml_assertion_seen PRIMARY KEY (org_id, id);
ALTER TABLE app.saml_assertion_seen ADD CONSTRAINT uq_saml_assertion_seen UNIQUE (org_id, identity_provider_id, kind, value);
ALTER TABLE app.saml_assertion_seen ADD CONSTRAINT fk_saml_assertion_seen_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.saml_assertion_seen ADD CONSTRAINT fk_saml_assertion_seen_identity_provider_id FOREIGN KEY (org_id, identity_provider_id) REFERENCES app.identity_provider (org_id, id);
CREATE INDEX ix_saml_assertion_seen_expires ON app.saml_assertion_seen (org_id, expires_at);
ALTER TABLE app.saml_assertion_seen ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.saml_assertion_seen FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.saml_assertion_seen AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.saml_assertion_seen FROM PUBLIC;
GRANT SELECT, INSERT, DELETE ON app.saml_assertion_seen TO ww_app;
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.saml_assertion_seen FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.saml_assertion_seen FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.saml_assertion_seen FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys();
