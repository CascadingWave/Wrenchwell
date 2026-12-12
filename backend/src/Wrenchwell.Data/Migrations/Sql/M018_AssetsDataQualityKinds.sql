-- M018 (round R4, assets): two data-quality kinds the asset checks record (AST-06 naming convention, AST-18 purchase
-- date after install date). Additive: the kind CHECK is widened; no existing value is removed or renamed.
ALTER TABLE app.data_quality_item DROP CONSTRAINT data_quality_item_kind_check;
ALTER TABLE app.data_quality_item ADD CONSTRAINT data_quality_item_kind_check CHECK (kind IN (
  'duplicate_serial','similar_name','catch_all_asset','tag_reuse','missing_field','import_warning','meter_decrease',
  'naming_convention','date_order'));
