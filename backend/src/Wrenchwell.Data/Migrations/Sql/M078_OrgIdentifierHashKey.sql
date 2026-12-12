-- M078 (Run 7 round R2b, CO-R7-15 CSE-26a; rulings register row CO-R7-15 / CSE-26a; Orchestrator ruling Q1 on the operator
-- grant). Additive only: M001-M077 are not edited. No table is created. Old audit rows are never rewritten (audit is
-- append-only and hash-chained): payloads written before this migration keep the unsalted 12-digit prefix.
-- 1. platform.organization.identifier_hash_key bytea NOT NULL: a per-organization key for the keyed (HMAC-SHA256) email
--    hash written into audit payloads (contact_email_hash, entered_for.email_hash). Default: 32 bytes from built-in
--    functions only (sha256 over two random UUIDs, no extension), evaluated per row, so ADD COLUMN backfills every existing
--    organization with its own key and every new organization (bootstrap-admin, provisioning, sandbox, tenant-import)
--    gets one without naming the column. tenant-export does not carry it (organization.json lists its columns), so an
--    imported organization gets a fresh key at the target (no code compares prefixes across installations).
-- 2. Nobody but the owner reads the key column:
--    - ww_app already holds only a column-level SELECT on platform.organization (M002 + M072 column lists); the new column
--      is not in it and is not added.
--    - ww_operator (ruling Q1): the table-level SELECT and UPDATE of M002 are revoked (which also drops its M072 column
--      grants) and re-granted as column lists naming every column EXCEPT identifier_hash_key; INSERT stays table-level
--      (provisioning names its columns; the key comes from the default). Every column the operator code reads or writes
--      (the generated Organization entity, the M072 sandbox columns, raw SQL by code, status, name, time zone) is in
--      the lists. A later column added to platform.organization must be granted to ww_operator explicitly.
-- 3. platform.org_identifier_hash_key() RETURNS bytea: SECURITY DEFINER (owner ww_owner, the migration role), STABLE,
--    search_path pg_catalog, pg_temp; it answers the key of the CURRENT organization only (current_setting('app.org_id'))
--    and no row (NULL) without one. EXECUTE revoked from PUBLIC and granted to ww_app only (not ww_operator). The service
--    reads it once per unit of work; it is never exposed by an API.
-- Locks: ADD COLUMN with a volatile default rewrites platform.organization under ACCESS EXCLUSIVE (one row per
-- organization, a small registry table); REVOKE, GRANT and CREATE FUNCTION are catalog-only.

-- ---------------------------------------------------------------- 1. the key column
ALTER TABLE platform.organization ADD COLUMN identifier_hash_key bytea
  DEFAULT sha256(uuid_send(gen_random_uuid()) || uuid_send(gen_random_uuid())) NOT NULL;
ALTER TABLE platform.organization ADD CONSTRAINT ck_organization_identifier_hash_key CHECK (length(identifier_hash_key) = 32);

-- ---------------------------------------------------------------- 2. ww_operator: column lists without the key (ruling Q1)
REVOKE SELECT, UPDATE ON platform.organization FROM ww_operator;
GRANT SELECT (id, code, name, name_normalized, status, provisioned_from_template_id, provisioned_template_version, deployment_mode,
              default_time_zone, default_language, default_currency, created_at, created_by, updated_at, updated_by, row_version,
              org_kind, sandbox_parent_org_id, sandbox_seed_state, sandbox_last_reset_at)
  ON platform.organization TO ww_operator;
GRANT UPDATE (id, code, name, status, provisioned_from_template_id, provisioned_template_version, deployment_mode,
              default_time_zone, default_language, default_currency, created_at, created_by, updated_at, updated_by, row_version,
              org_kind, sandbox_parent_org_id, sandbox_seed_state, sandbox_last_reset_at)
  ON platform.organization TO ww_operator;

-- ---------------------------------------------------------------- 3. the current organization's key, for the application role
CREATE FUNCTION platform.org_identifier_hash_key() RETURNS bytea
  LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
  SELECT o.identifier_hash_key FROM platform.organization o
  WHERE o.id = NULLIF(current_setting('app.org_id', true), '')::uuid
$$;
REVOKE ALL ON FUNCTION platform.org_identifier_hash_key() FROM PUBLIC;
GRANT EXECUTE ON FUNCTION platform.org_identifier_hash_key() TO ww_app;
