-- M279 (Run 15 round R7, the links of a food corrective action; Functional Spec Pack D R7 sections 3.2, 3.5 and 10 (proposed M320);
-- FDA-39, FDA-41; rc_R7 R7-RC11 (the CHECK is rebuilt from the CURRENT list on disk, which holds qualification since M219, not the M113
-- list G5 quotes); Addendum PD28, PD31; fork F1600 (the next free number)). Relaxing only: M001-M130 and M200-M278 are not edited.
-- No new table, no data change: every existing link keeps its kind.
-- 1. app.pack_record_link link kind (the M113 unnamed CHECK pack_record_link_link_kind_check, last restated by M219) gains
--    calibration_record (a corrective action names the calibration record that triggered it, FDA-39) and work_order_step (a corrective
--    action or correction drafted from a failed step names that step, FDA-41). The M219 list (M113 list plus qualification) is restated in
--    full and the constraint name is kept (Run12SafetyR3SchemaTests S13 reads it by name). target_id has no foreign key (a link is
--    polymorphic, M113); that the target exists in the caller's organization is the service's 404, and RLS keeps the link row in its
--    organization. ck_pack_record_link_not_self, ux_pack_record_link_open and ix_pack_record_link_target are unchanged and serve the new
--    kinds (the by-target read leads with org_id, link_kind).
-- Unchanged: the triggers, RLS (ENABLE and FORCE, ww_tenant_isolation) and the grants (SELECT, INSERT, UPDATE; no DELETE). No SECURITY
-- DEFINER function.
-- Re-runnable: the CHECK is dropped IF EXISTS before it is added.
-- Locks: the CHECK swap is a DROP then ADD NOT VALID (a short ACCESS EXCLUSIVE lock on app.pack_record_link, no scan) then VALIDATE (a
-- scan without rewrite under SHARE UPDATE EXCLUSIVE: reads and writes are not blocked). pack_record_link holds a few rows per pack record.

ALTER TABLE app.pack_record_link DROP CONSTRAINT IF EXISTS pack_record_link_link_kind_check;
ALTER TABLE app.pack_record_link ADD CONSTRAINT pack_record_link_link_kind_check CHECK (
  link_kind IN ('work_order','asset','permit','document','document_revision','pack_record','inspection','incident','review_task','qualification',
                'calibration_record','work_order_step')) NOT VALID;
ALTER TABLE app.pack_record_link VALIDATE CONSTRAINT pack_record_link_link_kind_check;
