-- M021 (round R5, labels, AST-24): sheet geometry and code settings for app.label_format. The PDM table names the page
-- size and grid but not where the labels sit on the sheet, so a printed sheet could not line up with a real label
-- stock (for example an A4 2 x 7 sheet has a 15 mm top margin and labels smaller than page / grid). Additive only:
-- nullable margins and gaps (null = 0, labels fill the page evenly), QR error correction and quiet zone with
-- defaults, and one name per organization so the baseline formats are seeded idempotently.
ALTER TABLE app.label_format ADD COLUMN margin_top_mm numeric(7,2) CHECK (margin_top_mm IS NULL OR margin_top_mm >= 0);
ALTER TABLE app.label_format ADD COLUMN margin_left_mm numeric(7,2) CHECK (margin_left_mm IS NULL OR margin_left_mm >= 0);
ALTER TABLE app.label_format ADD COLUMN gap_x_mm numeric(7,2) CHECK (gap_x_mm IS NULL OR gap_x_mm >= 0);
ALTER TABLE app.label_format ADD COLUMN gap_y_mm numeric(7,2) CHECK (gap_y_mm IS NULL OR gap_y_mm >= 0);
ALTER TABLE app.label_format ADD COLUMN qr_error_correction text DEFAULT 'M' CHECK (qr_error_correction IN ('L','M','Q','H')) NOT NULL;
ALTER TABLE app.label_format ADD COLUMN quiet_zone_modules smallint DEFAULT 4 CHECK (quiet_zone_modules BETWEEN 1 AND 10) NOT NULL;
CREATE UNIQUE INDEX uq_label_format_name ON app.label_format (org_id, lower(name));
