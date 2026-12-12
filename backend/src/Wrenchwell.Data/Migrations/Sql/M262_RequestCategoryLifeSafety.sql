-- M262 (Run 13b round R3, the life-safety concern request category; HCF-46). Additive only: M001-M130 and M200-M261 are not edited. No
-- new table, no data change: every existing category gets sets_safety_flag false and a null urgency floor and pack item code, which every
-- CHECK and the partial index hold.
-- app.request_category (M034) gains:
-- 1. sets_safety_flag boolean NOT NULL DEFAULT false: a request in the category is safety flagged (ORed into work_request.safety_flag).
-- 2. urgency_floor text NULL: the least urgency a request in the category gets (raised to it, never lowered); one of the
--    work_request.suggested_urgency values low, normal, urgent (M033) when set (ck_request_category_urgency_floor).
-- 3. pack_item_code text NULL: the code of the request_categories item of a switched-on pack the category was provisioned from, 1 to 120
--    characters when set (the M127 item code bound; ck_request_category_pack_item_code). Null for a licensee category.
--    ux_request_category_pack_item (org_id, pack_item_code) WHERE pack_item_code IS NOT NULL: a pack-provisioned category exists once per
--    organization (the provisioner's idempotency; a renamed or deactivated category still holds its code, so it is never provisioned again).
--    The code is written at insert by the provisioner; the service never changes it (no trigger is added for it: the table's trigger set
--    is pinned by RequestCategoryIsolationTests, as M127 left its pack_item_code columns writable).
-- The table stays as M034 left it: ENABLE and FORCE ROW LEVEL SECURITY with ww_tenant_isolation, SELECT, INSERT, UPDATE to ww_app (no
-- DELETE), tg_reject_delete, tg_reject_truncate, tg_bump_row_version and tg_immutable_keys (system_code, created_at, created_by). The new
-- columns are not added to tg_immutable_keys (the flag and the floor are licensee-editable configuration, audited by the service).
-- No function and no trigger is added.
-- Re-runnable: ADD COLUMN IF NOT EXISTS, each CHECK dropped IF EXISTS before it is added, and CREATE UNIQUE INDEX IF NOT EXISTS.
-- Locks: ADD COLUMN with a constant default or nullable is catalog only (no rewrite); each CHECK is added NOT VALID (a short ACCESS
-- EXCLUSIVE lock, no scan) and validated after (a scan without rewrite under SHARE UPDATE EXCLUSIVE); the partial unique index builds on
-- a small configuration table (CREATE INDEX takes a SHARE lock for its build).

-- ---------------------------------------------------------------- 1. sets_safety_flag
ALTER TABLE app.request_category ADD COLUMN IF NOT EXISTS sets_safety_flag boolean NOT NULL DEFAULT false;

-- ---------------------------------------------------------------- 2. urgency_floor
ALTER TABLE app.request_category ADD COLUMN IF NOT EXISTS urgency_floor text;
ALTER TABLE app.request_category DROP CONSTRAINT IF EXISTS ck_request_category_urgency_floor;
ALTER TABLE app.request_category ADD CONSTRAINT ck_request_category_urgency_floor CHECK (urgency_floor IS NULL OR urgency_floor IN ('low','normal','urgent')) NOT VALID;
ALTER TABLE app.request_category VALIDATE CONSTRAINT ck_request_category_urgency_floor;

-- ---------------------------------------------------------------- 3. pack_item_code
ALTER TABLE app.request_category ADD COLUMN IF NOT EXISTS pack_item_code text;
ALTER TABLE app.request_category DROP CONSTRAINT IF EXISTS ck_request_category_pack_item_code;
ALTER TABLE app.request_category ADD CONSTRAINT ck_request_category_pack_item_code CHECK (pack_item_code IS NULL OR char_length(pack_item_code) BETWEEN 1 AND 120) NOT VALID;
ALTER TABLE app.request_category VALIDATE CONSTRAINT ck_request_category_pack_item_code;
CREATE UNIQUE INDEX IF NOT EXISTS ux_request_category_pack_item ON app.request_category (org_id, pack_item_code) WHERE pack_item_code IS NOT NULL;
