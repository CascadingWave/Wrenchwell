-- M026 (Run 2, C-02 passkeys; decision D3, Identity addendum section 3.1): what app.passkey needs for WebAuthn sign-in.
-- Additive only. The addendum and change set call this migration M027; by the Gate 3 ruling F3 (numbering by build order:
-- M026 passkey, M027 SAML, M028 custody) it is M026.
-- 1. Five columns recorded from the registration ceremony: the transports the authenticator reported, its AAGUID (null
--    when the authenticator sends none or the all-zero value), the backup-eligible and backed-up flags, and whether user
--    verification was performed at registration. The user handle is derived, not stored (no column).
-- 2. A credential id is unique across all organizations (sign-in looks the credential up before the organization is
--    known). The per-organization constraint uq_passkey_credential stays.
-- No new table, no grant change (SELECT, INSERT, UPDATE for ww_app; no DELETE), row-level security unchanged
-- (ENABLE + FORCE + ww_tenant_isolation from M004).
ALTER TABLE app.passkey ADD COLUMN transports text[] DEFAULT '{}' NOT NULL;
ALTER TABLE app.passkey ADD COLUMN aaguid uuid;
ALTER TABLE app.passkey ADD COLUMN backup_eligible boolean DEFAULT false NOT NULL;
ALTER TABLE app.passkey ADD COLUMN backed_up boolean DEFAULT false NOT NULL;
ALTER TABLE app.passkey ADD COLUMN uv_initialized boolean DEFAULT false NOT NULL;
CREATE UNIQUE INDEX ux_passkey_credential_global ON app.passkey (credential_id);
