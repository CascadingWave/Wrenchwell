-- M274 (Run 15 round R5, the Food permission area's verb word reclassify; Functional Spec Pack D R5 section 7; Developer fork F1609 (SA23,
-- RC4): R5 adds the area food with the verbs view, create and reclassify; Addendum PD31, fork F1600: the next free number). Relaxing only:
-- M001-M130 and M200-M273 are not edited (M251 stays frozen). No new table, no data change.
-- platform.permission action CHECK (permission_action_check, last restated by M251) widened with the one new verb word reclassify
-- (food.reclassify: a change of a food-contact classification, F1609). food.view and food.create reuse the existing words. The full M251
-- list is restated (39 verbs) plus the one (40); every existing value is kept.
-- The permission rows themselves are platform data seeded by SystemSeeder from system-seed.json (permission_areas food, area_actions food),
-- not here. No baseline role is given the area here or in the provisioning (role grants are RS). The Run 6 scan that forbids this CHECK in
-- M069+ needs a fifth disclosed allow-list entry (Run6RoundR1ReportingTests, as M117, M223, M245 and M251).
-- Locks: platform.permission is small (one CHECK dropped and re-added NOT VALID, then validated: a short scan, no rewrite).

-- ---------------------------------------------------------------- 1. permission verbs (F1609)
ALTER TABLE platform.permission DROP CONSTRAINT permission_action_check;
ALTER TABLE platform.permission ADD CONSTRAINT permission_action_check CHECK (action IN (
  'view','create','edit','approve','sign','close','export','administer',
  'triage','spam','assign','pick','execute','verify','verify_remote','reopen','correct','view_costs','override','import','view_internal',
  'suspend','move','freeze','availability','generate','enable',
  'receive','issue','adjust','transfer','count','order',
  'templates','acknowledge_floor',
  'accept_history',
  'release_schedule',
  'decide_start','approve_migration',
  'reclassify')) NOT VALID;
ALTER TABLE platform.permission VALIDATE CONSTRAINT permission_action_check;
