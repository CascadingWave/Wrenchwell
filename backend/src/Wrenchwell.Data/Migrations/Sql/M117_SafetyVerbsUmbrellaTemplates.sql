-- M117 (Run 12 round R1, Pack A Safety foundation; Functional Spec Safety R1 sections 2.5, 5, 8; Addendum S3, S7, S22, S31; forks F506,
-- F521, F524, F537, F550). Additive or relaxing only: M001-M116 and M200-M210 are not edited.
-- 1. platform.permission action CHECK widened with the two new verb words templates (permits.templates) and acknowledge_floor
--    (retention.acknowledge_floor); the full M059 list is restated (33 verbs) plus the two (35). pack_records.approve and
--    permits.administer use existing verb words. The permission rows themselves are platform data seeded by SystemSeeder from
--    system-seed.json (permission_areas, area_actions, sensitive_actions), not here. No baseline role receives a new verb (S22, F537): grants
--    come only from role templates. The Run 6 scan that forbids this CHECK in M069+ names M117 as its one allowed entry (disclosed, F524).
-- 2. platform.pack gains umbrella_code (S3: the ten Safety family packs carry umbrella_code safety; null for an umbrella or a stand-alone
--    pack); it names another pack's code (FK to uq_pack_code), never the pack itself.
-- 3. app.role gains template_code (S22: a role instantiated from a role template of the pack content; null for every other role),
--    write-once.
-- 4. platform.pack_flag_definition gains family_code (F521: the family pack a flag belongs to, for example a Safety family; null for
--    existing definitions); pack-defined flag codes are prefixed safety. by the content (F513), a code CHECK is not added (codes exist).
-- Locks: platform.permission is small (one CHECK, NOT VALID then validated); ADD COLUMN (nullable, catalog-only) on platform.pack,
-- app.role and platform.pack_flag_definition; one FK on platform.pack (a few rows); new trigger and indexes.

-- ---------------------------------------------------------------- 1. permission verbs (S22, S31)
ALTER TABLE platform.permission DROP CONSTRAINT permission_action_check;
ALTER TABLE platform.permission ADD CONSTRAINT permission_action_check CHECK (action IN (
  'view','create','edit','approve','sign','close','export','administer',
  'triage','spam','assign','pick','execute','verify','verify_remote','reopen','correct','view_costs','override','import','view_internal',
  'suspend','move','freeze','availability','generate','enable',
  'receive','issue','adjust','transfer','count','order',
  'templates','acknowledge_floor')) NOT VALID;
ALTER TABLE platform.permission VALIDATE CONSTRAINT permission_action_check;

-- ---------------------------------------------------------------- 2. pack umbrella (S3)
ALTER TABLE platform.pack ADD COLUMN umbrella_code text CONSTRAINT ck_pack_umbrella_code CHECK (umbrella_code IS NULL OR (char_length(umbrella_code) BETWEEN 1 AND 40 AND umbrella_code ~ '^[a-z][a-z0-9_]*$'));
ALTER TABLE platform.pack ADD CONSTRAINT ck_pack_umbrella_not_self CHECK (umbrella_code IS NULL OR umbrella_code <> code);
ALTER TABLE platform.pack ADD CONSTRAINT fk_pack_umbrella_code FOREIGN KEY (umbrella_code) REFERENCES platform.pack (code);
CREATE INDEX ix_pack_umbrella_code ON platform.pack (umbrella_code) WHERE umbrella_code IS NOT NULL;

-- ---------------------------------------------------------------- 3. role template (S22)
ALTER TABLE app.role ADD COLUMN template_code text CONSTRAINT ck_role_template_code CHECK (template_code IS NULL OR template_code ~ '^[a-z][a-z0-9_.]{0,79}$');
CREATE INDEX ix_role_template_code ON app.role (org_id, template_code) WHERE template_code IS NOT NULL;
CREATE TRIGGER tg_c_role_template_write_once BEFORE UPDATE ON app.role FOR EACH ROW EXECUTE FUNCTION app.tg_r3_write_once('template_code');

-- ---------------------------------------------------------------- 4. flag family (F521)
ALTER TABLE platform.pack_flag_definition ADD COLUMN family_code text CONSTRAINT ck_pack_flag_definition_family_code CHECK (family_code IS NULL OR (char_length(family_code) BETWEEN 1 AND 40 AND family_code ~ '^[a-z][a-z0-9_]*$'));
CREATE INDEX ix_pack_flag_definition_family_code ON platform.pack_flag_definition (family_code) WHERE family_code IS NOT NULL;
