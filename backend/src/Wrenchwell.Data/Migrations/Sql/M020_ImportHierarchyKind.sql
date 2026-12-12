-- M020 (round R5a, imports; decision D57): the asset hierarchy template (parent links for assets already imported,
-- AST-08) is its own import kind. Additive: the target_kind CHECK is widened; no existing value is removed or renamed.
ALTER TABLE platform.import_template DROP CONSTRAINT import_template_target_kind_check;
ALTER TABLE platform.import_template ADD CONSTRAINT import_template_target_kind_check CHECK (target_kind IN (
  'asset_classes','locations','assets','meters','meter_readings',
  'asset_hierarchy'));
