-- M219 (Run 13 round R4, Pack B Fleet inspector qualification and official out-of-service order; Functional Spec Fleet R4 section 2 (the
-- three certain schema changes); Addendum FL6, FL20, FL21; build contract r4_contract.md items 6 and 7; ruling F1224). Additive and relaxing
-- only: M001-M130 and M200-M218 are not edited. No new table, no data change (existing rows keep the default or a value the widened CHECK
-- still holds). Every touched table already has FORCE RLS and ww_tenant_isolation; the new columns inherit it.
-- 1. app.qualification_type (FLT-44, FLT-45, FLT-47; FL20, FL6):
--    a. basis_schema jsonb NULL: the structured basis a qualification of the type must carry (basis choices, attestation ticks, assessor,
--       evidence), pack data read by the qualification save (422 qualification_basis_incomplete); a JSON object when set
--       (ck_qualification_type_basis_schema). Null keeps every existing type saved as before. Presence only, never adequacy (FL20).
--    b. ends_on_deactivation boolean NOT NULL DEFAULT false: a current qualification of the type ends when its holder is deactivated (the
--       deactivation ends it in the same transaction, identity.qualification.ended_by_deactivation). Every existing type keeps false.
--    Both are updatable (a newer pack content version re-applies them); the M004 tg_immutable_keys is unchanged.
-- 2. app.pack_record_link link kind (M113 unnamed CHECK pack_record_link_link_kind_check) gains qualification (FLT-44, FLT-47): an inspector
--    evidence record names the qualification row it supports, the source of the qualification.ended anchor (FL6). target_id stays a
--    polymorphic key with no FK (RLS makes a foreign id invisible); the open-link index ux_pack_record_link_open and the reverse lookup index
--    ix_pack_record_link_target (org_id, link_kind, target_id) already serve the anchor read. The M113 list is restated in full.
-- 3. app.asset_status_event (FLT-48; FL21; F1224):
--    a. asset_status_event_source_check (M125) gains official_order: the out-of-service episode an official order sets through the existing
--       out-of-service service names its source; the M125 list is restated in full.
--    b. ck_asset_status_event_work_order (M125) is restated: an official_order row may name one of the order's repair work orders or none
--       (the order exists before its repairs have orders), like the by-check sources; work_order and out_of_service rows keep their order;
--       manual and import rows still name none.
-- Not changed (already served by the schema): the disposal guard open_official_order records its decision in app.asset_disposal_decision
-- with blocker_kind out_of_service_order (M212, F1224); the order itself is a pack record (app.pack_record, M089), its repairs and sticker
-- ticks are entries (app.pack_record_entry, M113); the out-of-service reason "official order" is a config list value; the class key
-- return_blocking_record_types is app.asset_class.pack_config data (M211); qualification_requirement subject kind checklist_template (M097).
-- Locks: ADD COLUMN nullable, or with a constant default (catalog only, no rewrite); the new CHECK is added NOT VALID and validated after (a
-- scan without rewrite under SHARE UPDATE EXCLUSIVE); each restated CHECK is a DROP then ADD NOT VALID then VALIDATE: a short ACCESS EXCLUSIVE
-- lock on app.qualification_type and app.pack_record_link (small), and on app.asset_status_event, the largest table touched (the append-only
-- status history of every asset): its two VALIDATE scans read every row without blocking reads or inserts.

-- ---------------------------------------------------------------- 1a. qualification_type basis schema
ALTER TABLE app.qualification_type ADD COLUMN basis_schema jsonb;
ALTER TABLE app.qualification_type ADD CONSTRAINT ck_qualification_type_basis_schema CHECK (
  basis_schema IS NULL OR jsonb_typeof(basis_schema) = 'object') NOT VALID;
ALTER TABLE app.qualification_type VALIDATE CONSTRAINT ck_qualification_type_basis_schema;

-- ---------------------------------------------------------------- 1b. qualification_type ends on deactivation
ALTER TABLE app.qualification_type ADD COLUMN ends_on_deactivation boolean DEFAULT false NOT NULL;

-- ---------------------------------------------------------------- 2. pack_record_link kind qualification
ALTER TABLE app.pack_record_link DROP CONSTRAINT pack_record_link_link_kind_check;
ALTER TABLE app.pack_record_link ADD CONSTRAINT pack_record_link_link_kind_check CHECK (
  link_kind IN ('work_order','asset','permit','document','document_revision','pack_record','inspection','incident','review_task','qualification')) NOT VALID;
ALTER TABLE app.pack_record_link VALIDATE CONSTRAINT pack_record_link_link_kind_check;

-- ---------------------------------------------------------------- 3a. asset_status_event source official_order
ALTER TABLE app.asset_status_event DROP CONSTRAINT asset_status_event_source_check;
ALTER TABLE app.asset_status_event ADD CONSTRAINT asset_status_event_source_check CHECK (
  source IS NULL OR source IN ('manual','work_order','out_of_service','import','preuse','inspection','step_limit','official_order')) NOT VALID;
ALTER TABLE app.asset_status_event VALIDATE CONSTRAINT asset_status_event_source_check;

-- ---------------------------------------------------------------- 3b. asset_status_event work order of an order-set episode (optional)
ALTER TABLE app.asset_status_event DROP CONSTRAINT ck_asset_status_event_work_order;
ALTER TABLE app.asset_status_event ADD CONSTRAINT ck_asset_status_event_work_order CHECK (
  coalesce(source, '') IN ('preuse','inspection','step_limit','official_order')
  OR (coalesce(source, '') IN ('work_order','out_of_service')) = (work_order_id IS NOT NULL)) NOT VALID;
ALTER TABLE app.asset_status_event VALIDATE CONSTRAINT ck_asset_status_event_work_order;
