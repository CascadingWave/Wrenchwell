-- M251 (Run 14 round R7, the additive refrigerant decision verbs; REF-73; Addendum RR27, RC4, RC16; ruling F1465). Relaxing only:
-- M001-M130 and M200-M250 are not edited (M223 and M245 stay frozen). No new table, no data change.
-- platform.permission action CHECK (permission_action_check, last restated by M245) widened with the two new verb words decide_start
-- (refrigerant.decide_start: decide a corrected start record, REF-36) and approve_migration (refrigerant.approve_migration: approve a clock
-- migration, REF-35). refrigerant.correct reuses the existing word correct (already in the list). The full M245 list is restated (37 verbs)
-- plus the two (39); every existing value is kept.
-- The permission rows themselves are platform data seeded by SystemSeeder from system-seed.json (area_actions refrigerant, sensitive_actions),
-- not here. Both words are template-only (TemplateOnlyPermissions, Access.Contracts): no baseline role holds them, and no role grant is
-- written by this migration (role grants are RS). The Run 6 scan that forbids this CHECK in M069+ needs a fourth disclosed allow-list entry
-- (Run6RoundR1ReportingTests, as M117, M223 and M245).
-- Locks: platform.permission is small (one CHECK dropped and re-added NOT VALID, then validated: a short scan, no rewrite).

-- ---------------------------------------------------------------- 1. permission verbs (RR27, RC4, F1465)
ALTER TABLE platform.permission DROP CONSTRAINT permission_action_check;
ALTER TABLE platform.permission ADD CONSTRAINT permission_action_check CHECK (action IN (
  'view','create','edit','approve','sign','close','export','administer',
  'triage','spam','assign','pick','execute','verify','verify_remote','reopen','correct','view_costs','override','import','view_internal',
  'suspend','move','freeze','availability','generate','enable',
  'receive','issue','adjust','transfer','count','order',
  'templates','acknowledge_floor',
  'accept_history',
  'release_schedule',
  'decide_start','approve_migration')) NOT VALID;
ALTER TABLE platform.permission VALIDATE CONSTRAINT permission_action_check;
