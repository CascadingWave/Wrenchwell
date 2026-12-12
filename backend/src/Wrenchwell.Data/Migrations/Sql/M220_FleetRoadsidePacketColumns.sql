-- M220 (Run 13 round R4, Pack B Fleet roadside inspection clocks and vehicle file packet; Functional Spec Fleet R4 sections 2 and 4; Addendum
-- FL21, FL22; build contract r4_contract.md items 2, 3, 8; rulings F1213, F1215). Additive and relaxing only: M001-M130 and M200-M219 are not
-- edited. No new table, no data change. Each section is what the R4 tests and the existing cover and clock machinery need beyond the spec's
-- three certain changes (M219); each stands alone and can be removed before first apply if the Developer builds the behaviour another way.
-- 1. (removed before first apply by Developer ruling F1283, fork B1: the Run 12 R3 clock-subject design (M122) is kept; the roadside
--    clocks hang from a review task on the roadside pack record, so ck_work_order_clock_subject_kind is unchanged.)
-- 2. app.packet_required_item item kind (M110 unnamed CHECK packet_required_item_item_kind_check) gains latest_passing, count and flag
--    (FLT-50; FL22; structural Z3 cover item kinds): the vehicle packet's cover items (the latest passing record of a type, a count such as
--    the late entries, a flag such as no outside copy on file) are pack content materialized at switch-on like every packet required item
--    (CoverSheetBuilder reads app.packet_required_item through IRequiredItemSource and picks the finder by item kind). The M110 list is
--    restated in full. record_type vehicle already fits the M110 code pattern.
-- 3. app.background_job_record.packet_include_tamper_check boolean NULL (FLT-50-AC3; FL22): the request's includeTamperCheck choice, read by
--    the packet job, which then quotes the latest administrator-run audit chain result (the packet never runs or seals the check). Null: not
--    asked (every existing job row). The M110 packet_cover precedent (a packet parameter on its job row).
-- Not changed (already served by the schema): the vehicle packet kind needs no CHECK (app.background_job_record.related_type is a 1 to 60
-- text, M007); the board and files-in-retention sources are a code registry (PackReportSources.Served), the report definitions, tiles and
-- measures are pack content; hour clocks on a duration template (M085) and the counting keys start_day_counts, end_inclusive and roll
-- (app.clock_template_version, M046); review tasks on a pack record (app.review_task subject_kind pack_record, M086); the retention anchor
-- pack_record.field:<code> (M217).
-- Locks: ADD COLUMN nullable without default (catalog only, no rewrite); the restated CHECK is a DROP then ADD NOT VALID then VALIDATE: a
-- short ACCESS EXCLUSIVE lock on app.packet_required_item (small reference data); the VALIDATE scan reads every row without blocking.

-- ---------------------------------------------------------------- 2. packet_required_item cover item kinds
ALTER TABLE app.packet_required_item DROP CONSTRAINT packet_required_item_item_kind_check;
ALTER TABLE app.packet_required_item ADD CONSTRAINT packet_required_item_item_kind_check CHECK (
  item_kind IN ('document','certification','record','inspection','attachment_category','latest_passing','count','flag')) NOT VALID;
ALTER TABLE app.packet_required_item VALIDATE CONSTRAINT packet_required_item_item_kind_check;

-- ---------------------------------------------------------------- 3. background_job_record tamper check choice
ALTER TABLE app.background_job_record ADD COLUMN packet_include_tamper_check boolean;
