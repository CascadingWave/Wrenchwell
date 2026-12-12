-- M244 (Run 14 round R5, the read of the clocks that hang from review tasks on a subject; Functional Spec Refrigerant R5 sections 4
-- (RegulatedClockDisposalGuard widened) and 5 (GET /assets/{id}/retire-blockers, plan and request clocks panel); REF-53, REF-58; Addendum
-- RR12, RR22, RC16). Not in spec 2.2 (a disclosed addition; the Developer may remove it before first apply if the query plans say it is not
-- needed). Additive only: M001-M130 and M200-M243 are not edited. No new table, no data change, no column.
-- The widened guard asks, for one asset: the regulated clocks whose review task has as subject a pack record of this asset, in ANY task
-- state (the clock outlives a completed task). app.review_task has only ux_review_task_open_subject (M086, M116), which leads with
-- template_id and covers open tasks only, so the guard and the panels would scan the organization's review tasks.
-- ix_review_task_subject (org_id, subject_kind, subject_id) WHERE subject_id IS NOT NULL: leads with org_id (tenant-owned table), skips the
-- batch tasks (subject_id null, M086 ck). The pack records of an asset come from ix_pack_record_asset_id (M089) and the clocks of a task
-- from ix_review_task_clock_id (M086) or ux_work_order_clock_subject_start (M085, subject review_task).
-- Locks: CREATE INDEX over app.review_task under SHARE (writes to review tasks wait for the build; a growing table, flagged for Gate 3:
-- the build is one scan, run inside the migration transaction like every index of the runner).

CREATE INDEX ix_review_task_subject ON app.review_task (org_id, subject_kind, subject_id) WHERE subject_id IS NOT NULL;
