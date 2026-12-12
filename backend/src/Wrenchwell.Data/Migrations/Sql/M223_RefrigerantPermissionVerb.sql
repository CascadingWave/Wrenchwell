-- M223 (Run 14 round R1, Pack C HVAC and refrigerant foundation; Functional Spec Refrigerant R1 sections 2.5 and 13; Addendum RR26, RR27,
-- RC4, RC16; rulings F1300, F1337). Additive only: M001-M130 and M200-M222 are not edited.
-- platform.permission action CHECK widened with the one new verb word accept_history (refrigerant.accept_history, RR26: a person accepts
-- imported history; template-only, never granted by a baseline role, RC4). The full M117 list is restated (35 verbs) plus the one (36).
-- Every other refrigerant verb (view, create, edit, approve, sign, export, administer) is an existing word. release_schedule is NOT added
-- here: R5 widens the CHECK for it (RC4, F1337). The permission rows themselves are platform data seeded by SystemSeeder from
-- system-seed.json (permission_areas, area_actions, sensitive_actions), not here. The Run 6 scan that forbids this CHECK in M069+ names
-- M117 as its allowed entry; M223 needs the same disclosed allow-list entry (Run6RoundR1ReportingTests).
-- Locks: platform.permission is small (one CHECK dropped and re-added NOT VALID, then validated: a short scan, no rewrite).

-- ---------------------------------------------------------------- 1. permission verbs (RR26, RR27, RC4)
ALTER TABLE platform.permission DROP CONSTRAINT permission_action_check;
ALTER TABLE platform.permission ADD CONSTRAINT permission_action_check CHECK (action IN (
  'view','create','edit','approve','sign','close','export','administer',
  'triage','spam','assign','pick','execute','verify','verify_remote','reopen','correct','view_costs','override','import','view_internal',
  'suspend','move','freeze','availability','generate','enable',
  'receive','issue','adjust','transfer','count','order',
  'templates','acknowledge_floor',
  'accept_history')) NOT VALID;
ALTER TABLE platform.permission VALIDATE CONSTRAINT permission_action_check;
