-- M125 (Run 12 round R4, Pack A Safety equipment and operators; fork F528; SAF-57, SAF-61, SAF-05, SAF-36). Additive and relaxing only:
-- M001-M124 and M200-M210 are not edited. No new table.
-- 1. app.asset_status_event.source (M039 unnamed CHECK asset_status_event_source_check) gains preuse, inspection and step_limit: an
--    out-of-service episode started by a check through the internal IOutOfServiceService (F528) names its source; the list is restated in
--    full. ck_asset_status_event_work_order (M041) is restated: work_order and out_of_service rows keep their order; a by-check row may name
--    the defect or follow-up order (or none, a check that could not raise one); manual and import rows still name none.
-- 2. app.qualification_type.expiry_warn_lead_days integer NULL (1 to 3660): the expiry reminder lead of a type, pack data (the platform
--    default rule value applies when it is null).
-- Locks: each CHECK swap takes a short ACCESS EXCLUSIVE lock (DROP then ADD NOT VALID), validated after under SHARE UPDATE EXCLUSIVE;
-- ADD COLUMN nullable without default is catalog only.

-- ---------------------------------------------------------------- 1. asset_status_event source
ALTER TABLE app.asset_status_event DROP CONSTRAINT asset_status_event_source_check;
ALTER TABLE app.asset_status_event ADD CONSTRAINT asset_status_event_source_check CHECK (
  source IS NULL OR source IN ('manual','work_order','out_of_service','import','preuse','inspection','step_limit')) NOT VALID;
ALTER TABLE app.asset_status_event VALIDATE CONSTRAINT asset_status_event_source_check;
ALTER TABLE app.asset_status_event DROP CONSTRAINT ck_asset_status_event_work_order;
ALTER TABLE app.asset_status_event ADD CONSTRAINT ck_asset_status_event_work_order CHECK (
  coalesce(source, '') IN ('preuse','inspection','step_limit')
  OR (coalesce(source, '') IN ('work_order','out_of_service')) = (work_order_id IS NOT NULL)) NOT VALID;
ALTER TABLE app.asset_status_event VALIDATE CONSTRAINT ck_asset_status_event_work_order;

-- ---------------------------------------------------------------- 2. qualification_type expiry reminder lead
ALTER TABLE app.qualification_type ADD COLUMN expiry_warn_lead_days integer;
ALTER TABLE app.qualification_type ADD CONSTRAINT ck_qualification_type_expiry_warn_lead_days CHECK (
  expiry_warn_lead_days IS NULL OR expiry_warn_lead_days BETWEEN 1 AND 3660) NOT VALID;
ALTER TABLE app.qualification_type VALIDATE CONSTRAINT ck_qualification_type_expiry_warn_lead_days;
