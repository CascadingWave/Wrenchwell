-- M029 (Run 3 round R1a, Work module; Functional Spec Work Orders v1 sections 4.1 and 5; architecture addendum section 4).
-- Additive only: three CHECKs are widened so the Work module can reuse existing platform tables; no existing value is
-- removed or renamed, and M006 and M008 are not edited.
-- 1. app.numbering_sequence.applies_to gains 'work_order' (the work order number, default prefix "WO-", 6 digits, never
--    restarts) and 'work_request' (the request number, used from the requests round).
-- 2. app.custom_field_definition.applies_to gains 'work_order' and 'work_request' (custom fields on work orders and
--    requests).
-- 3. app.custom_field_value.record_type gains the same two values, so the values of those fields can be stored (spec 4.1:
--    custom field values of a work order are custom_field_value rows with record_type 'work_order'). Not named in the R1a
--    contract; added here because item 2 is unusable without it.
ALTER TABLE app.numbering_sequence DROP CONSTRAINT numbering_sequence_applies_to_check;
ALTER TABLE app.numbering_sequence ADD CONSTRAINT numbering_sequence_applies_to_check CHECK (applies_to IN (
  'asset_short_code','import_batch',
  'work_order','work_request'));
ALTER TABLE app.custom_field_definition DROP CONSTRAINT custom_field_definition_applies_to_check;
ALTER TABLE app.custom_field_definition ADD CONSTRAINT custom_field_definition_applies_to_check CHECK (applies_to IN (
  'asset','location_node',
  'work_order','work_request'));
ALTER TABLE app.custom_field_value DROP CONSTRAINT custom_field_value_record_type_check;
ALTER TABLE app.custom_field_value ADD CONSTRAINT custom_field_value_record_type_check CHECK (record_type IN (
  'asset','location_node',
  'work_order','work_request'));
