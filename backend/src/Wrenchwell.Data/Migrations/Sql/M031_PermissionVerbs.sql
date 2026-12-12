-- M031 (Run 3 round R1a, Work module; Functional Spec Work Orders v1 section 8; change set section 8).
-- Additive only: the platform.permission action CHECK (M002) is widened so the four work areas (requests, work_orders,
-- checklists, comments) can hold their own verbs next to the eight classic actions. No existing value is removed or
-- renamed and M002 is not edited. The rows themselves are seeded by SystemSeeder from system-seed.json (area_actions);
-- the classic areas keep exactly the classic eight actions.
-- New verbs: triage, spam (requests); assign, pick, execute, verify, verify_remote, reopen, correct, view_costs, override,
-- import (work_orders); view_internal (comments).
ALTER TABLE platform.permission DROP CONSTRAINT permission_action_check;
ALTER TABLE platform.permission ADD CONSTRAINT permission_action_check CHECK (action IN (
  'view','create','edit','approve','sign','close','export','administer',
  'triage','spam','assign','pick','execute','verify','verify_remote','reopen','correct','view_costs','override','import','view_internal'));
