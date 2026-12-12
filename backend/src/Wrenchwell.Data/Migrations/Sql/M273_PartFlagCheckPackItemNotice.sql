-- M273 (Run 15 round R5, the pack-provisioned part check and its notice; Functional Spec Pack D R5 sections 3.7 and 3.8 (proposed M301);
-- FDA-10; Addendum PD31, fork F1600: the next free number). Additive only: M001-M130 and M200-M272 are not edited. No new table, no data
-- change: every existing check keeps both new columns null (a licensee check, no notice: the built behaviour).
-- app.part_flag_check gains:
-- 1. notice_type_code text NULL: the notification type a stored warning of this check is sent as (the part_checks item key notice_type,
--    a notification_types code; IAudienceNotifier). Null = no notice (the PEN-46 behaviour). ck_part_flag_check_notice_type_code: the
--    lower snake case code form, 1 to 60 characters (the bound of platform.notification_type.code, M002; the spec's {0,79} is tightened to
--    the column it names). Not a FK: a pack notification type is content, resolved by code at send time.
-- 2. pack_item_code text NULL: the code of the part_checks item of a switched-on pack this check was provisioned from (null for a licensee
--    check). ck_part_flag_check_pack_item_code: 1 to 120 characters, the M127 item code bound (as app.request_category.pack_item_code,
--    M262). The spec's pattern ^[a-z][a-z0-9_]{0,79}$ is NOT used for this column: shipped item codes are dotted
--    (food.non_food_grade_on_contact, spec 3.7) and that pattern would refuse the shipped item (spec-accuracy finding, disclosed).
--    ux_part_flag_check_pack_item (org_id, pack_code, pack_item_code) WHERE pack_item_code IS NOT NULL: a pack-provisioned check exists
--    once per organization, pack and item, retired or not (the provisioner finds it by code and never recreates a retired row; a race of
--    two switch-ons stores one row, the other 23505). The index also serves the provisioner's lookup.
-- Unchanged (spec 3.8): RLS (ENABLE and FORCE, ww_tenant_isolation), the grants (SELECT, INSERT, UPDATE; no DELETE),
-- tg_immutable_keys (part_attribute, created_at, created_by), tg_b_part_flag_check_write_once (retired_at, retired_by),
-- tg_bump_row_version, tg_reject_delete, tg_reject_truncate. pack_item_code is written at insert only by the provisioner (application
-- rule, as M262 left request_category.pack_item_code); it is not added to tg_immutable_keys because the spec keeps that trigger as it is.
-- Re-runnable: ADD COLUMN IF NOT EXISTS, each CHECK is dropped IF EXISTS before it is added, CREATE UNIQUE INDEX IF NOT EXISTS.
-- Locks: ADD COLUMN nullable without default (catalog only, no rewrite); each CHECK is added NOT VALID (a short ACCESS EXCLUSIVE lock, no
-- scan) and validated after (a scan without rewrite under SHARE UPDATE EXCLUSIVE); CREATE UNIQUE INDEX takes SHARE on app.part_flag_check
-- for the build (a small configuration table, a few rows per organization).

ALTER TABLE app.part_flag_check ADD COLUMN IF NOT EXISTS notice_type_code text;
ALTER TABLE app.part_flag_check ADD COLUMN IF NOT EXISTS pack_item_code text;
ALTER TABLE app.part_flag_check DROP CONSTRAINT IF EXISTS ck_part_flag_check_notice_type_code;
ALTER TABLE app.part_flag_check ADD CONSTRAINT ck_part_flag_check_notice_type_code CHECK (
  notice_type_code IS NULL OR notice_type_code ~ '^[a-z][a-z0-9_]{0,59}$') NOT VALID;
ALTER TABLE app.part_flag_check VALIDATE CONSTRAINT ck_part_flag_check_notice_type_code;
ALTER TABLE app.part_flag_check DROP CONSTRAINT IF EXISTS ck_part_flag_check_pack_item_code;
ALTER TABLE app.part_flag_check ADD CONSTRAINT ck_part_flag_check_pack_item_code CHECK (
  pack_item_code IS NULL OR char_length(pack_item_code) BETWEEN 1 AND 120) NOT VALID;
ALTER TABLE app.part_flag_check VALIDATE CONSTRAINT ck_part_flag_check_pack_item_code;
CREATE UNIQUE INDEX IF NOT EXISTS ux_part_flag_check_pack_item ON app.part_flag_check (org_id, pack_code, pack_item_code) WHERE pack_item_code IS NOT NULL;
