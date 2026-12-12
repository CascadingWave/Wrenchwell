-- M121 (Run 12 round R2b, Pack A Safety permits; Functional Spec Safety R2 section 4 "Clock"; Addendum S17 (d), (i); SAF-50 AC2 to AC4, AC7;
-- fork F670). Relaxing only: M001-M120 and M200-M210 are not edited.
-- Recording the anchor field of a permit (hot work: work_ended_at) creates ONE minimum-wait clock of subject kind permit (M120 widened the
-- subject kinds). The M085 companion ck_work_order_clock_subject allowed a clock without a work order only as a deadline clock, which needs a
-- clock template, a version and a due date; a permit's minimum wait has none of them (its length is the permit template version's
-- min_wait_minutes, its start the anchor value). The CHECK is restated with one more case: a clock of subject kind permit, without a work
-- order, naming its site, of rule type minutes (no template, version or due: ck_work_order_clock_deadline's minutes branch) and carrying its
-- earliest close (and so its early close mode, ck_work_order_clock_min_wait). The response-clock state machine never runs on it (state stays
-- not_started; the response breach sweep takes running clocks only). Every other subject keeps the M085 rule.
-- ux_work_order_clock_permit_wait: one minimum-wait clock per permit (the anchor is write-once; two concurrent anchors: one wins, the other
-- 23505, answered 409 anchor_already_set).
-- Locks: the CHECK swap is added NOT VALID and validated after (a short ACCESS EXCLUSIVE lock, a scan without rewrite); the partial unique
-- index is built on the permit clocks only (none exist before this release).

ALTER TABLE app.work_order_clock DROP CONSTRAINT ck_work_order_clock_subject;
ALTER TABLE app.work_order_clock ADD CONSTRAINT ck_work_order_clock_subject CHECK (
  num_nonnulls(work_order_id, subject_id) = 1
  AND ((subject_kind = 'work_order') = (work_order_id IS NOT NULL))
  AND (work_order_id IS NOT NULL OR (site_id IS NOT NULL AND (
        rule_type = 'deadline'
        OR (subject_kind = 'permit' AND rule_type = 'minutes' AND earliest_close_at IS NOT NULL))))) NOT VALID;
ALTER TABLE app.work_order_clock VALIDATE CONSTRAINT ck_work_order_clock_subject;

CREATE UNIQUE INDEX ux_work_order_clock_permit_wait ON app.work_order_clock (org_id, subject_id) WHERE subject_kind = 'permit';
