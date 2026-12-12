-- M245 (Run 14 round R5, the verb word release_schedule; Functional Spec Refrigerant R5 section 5; REF-48; Addendum RR18, RR27, RC4,
-- RC16; ruling F1337). Relaxing only: M001-M130 and M200-M244 are not edited (M223 stays frozen). No new table, no data change.
-- platform.permission action CHECK (permission_action_check, last restated by M223) widened with the one new verb word release_schedule
-- (refrigerant.release_schedule: a person releases an inspection schedule, REF-48; the verb named by R7 and added by R5 because R5
-- builds first, RC4, F1337). The full M223 list is restated (36 verbs) plus the one (37); every existing value is kept.
-- The permission row itself is platform data seeded by SystemSeeder from system-seed.json (area_actions refrigerant, sensitive_actions),
-- not here. The verb is template-only (TemplateOnlyPermissions, Access.Contracts): no baseline role holds it, and no shipped role
-- template grants it in this migration or in the seed (role grants are RS, F1410, F1418). The Run 6 scan that forbids this CHECK in
-- M069+ needs a third disclosed allow-list entry (Run6RoundR1ReportingTests, as M117 and M223).
-- Locks: platform.permission is small (one CHECK dropped and re-added NOT VALID, then validated: a short scan, no rewrite).

-- ---------------------------------------------------------------- 1. permission verbs (RR27, RC4, F1337)
ALTER TABLE platform.permission DROP CONSTRAINT permission_action_check;
ALTER TABLE platform.permission ADD CONSTRAINT permission_action_check CHECK (action IN (
  'view','create','edit','approve','sign','close','export','administer',
  'triage','spam','assign','pick','execute','verify','verify_remote','reopen','correct','view_costs','override','import','view_internal',
  'suspend','move','freeze','availability','generate','enable',
  'receive','issue','adjust','transfer','count','order',
  'templates','acknowledge_floor',
  'accept_history',
  'release_schedule')) NOT VALID;
ALTER TABLE platform.permission VALIDATE CONSTRAINT permission_action_check;
