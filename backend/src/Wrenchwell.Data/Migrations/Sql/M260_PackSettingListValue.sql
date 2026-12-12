-- M260 (Run 13b round R2, list-valued pack settings; HCF-21, HCF-26). Relaxing only: M001-M130 and M200-M259 are not edited. No new table,
-- no data change: every existing row is a boolean, number or string and still satisfies the new CHECK.
-- app.pack_site_setting.value (M213: jsonb_typeof IN boolean, number, string) also accepts an array, the value of a pack setting of type list
-- (the licensee's own warning leads and named roles). The service validates the items (codes of 1 to 60 characters or whole numbers, at
-- most max_items of the pack setting); the table keeps refusing an object and a JSON null.
-- The setting table stays as M213 left it otherwise (FORCE RLS, no DELETE grant, tg_reject_delete, tg_immutable_keys).
-- Re-runnable: both constraint names are dropped IF EXISTS before the new CHECK is added.
-- Locks: the CHECK is added NOT VALID (a short ACCESS EXCLUSIVE lock, no scan) and validated after (a scan without rewrite under SHARE
-- UPDATE EXCLUSIVE).

ALTER TABLE app.pack_site_setting DROP CONSTRAINT IF EXISTS pack_site_setting_value_check;
ALTER TABLE app.pack_site_setting DROP CONSTRAINT IF EXISTS ck_pack_site_setting_value;
ALTER TABLE app.pack_site_setting ADD CONSTRAINT ck_pack_site_setting_value CHECK (jsonb_typeof(value) IN ('boolean','number','string','array')) NOT VALID;
ALTER TABLE app.pack_site_setting VALIDATE CONSTRAINT ck_pack_site_setting_value;
