-- M264 (Run 15 round R1, the content version and meaning label kept on every signature; Functional Spec Pack D R1 sections 3.1 and 10;
-- REC-02, REC-05, REC-08; Addendum PD31, fork F1600: the next free number in build order after M263). Additive only: M001-M130 and
-- M200-M263 are not edited. No new table, no data change: every existing signature keeps null in the new columns and is never backfilled
-- (a backfill would be a change to a signature, refused by design; readers fall back to the live label and mark it, RC12).
-- 1. app.record_signature (M089, M095, M099, M115, M216) gains content_version_id uuid NULL (the pack content version in force for the
--    signer's organization when the signature was made; FK platform.pack_content_version, the M211 app.hold precedent) and meaning_label
--    text NULL (the label of the meaning as shown to the signer, 1 to 200 characters after trimming when set; ck_record_signature_meaning_label).
--    Both are written at insert only. The table stays fully frozen: tg_a_record_signature_frozen (M089, BEFORE UPDATE OR DELETE,
--    platform.tg_reject_update_delete WW001) refuses any UPDATE, so an UPDATE of the new columns is refused like any other; the BEFORE
--    INSERT triggers (tg_a_record_signature_signer, tg_b_record_signature_signed_at) do not read the new columns, so an insert carrying
--    them passes. ww_app keeps SELECT and INSERT only.
-- 2. app.signature (M038, M042, M044, M095) gains content_version_id uuid NULL (same FK; meaning_label already exists, M038). Written at
--    insert only. tg_signature_frozen (M044, BEFORE UPDATE) compares to_jsonb(NEW) - keep with to_jsonb(OLD) - keep, where keep lists only
--    the SG2 supersede columns, so every column it does not list, the new one included, is frozen without a change to the function: an
--    UPDATE of content_version_id is refused (WW001). The tg_immutable_keys column list (M038) is not widened (the frozen trigger covers it).
-- 3. An index on each new FK column (partial: most rows carry null), the M211 shape.
-- No view reads these tables (the reporting views name neither), no SECURITY DEFINER function is added.
-- Re-runnable: ADD COLUMN IF NOT EXISTS, every constraint dropped IF EXISTS before it is added, CREATE INDEX IF NOT EXISTS.
-- Locks: ADD COLUMN nullable with no default is catalog only (no rewrite); the CHECK and the FKs are added NOT VALID (a short lock, no scan;
-- the FK takes SHARE ROW EXCLUSIVE on platform.pack_content_version, a small table) and validated after (a scan without rewrite under
-- SHARE UPDATE EXCLUSIVE; every existing row is null, so nothing can fail). The indexes are built on tables of modest size (flagged here:
-- CREATE INDEX holds SHARE on the table while it builds, blocking signature inserts for that time).

-- ---------------------------------------------------------------- 1. app.record_signature
ALTER TABLE app.record_signature ADD COLUMN IF NOT EXISTS content_version_id uuid;
ALTER TABLE app.record_signature ADD COLUMN IF NOT EXISTS meaning_label text;
ALTER TABLE app.record_signature DROP CONSTRAINT IF EXISTS ck_record_signature_meaning_label;
ALTER TABLE app.record_signature ADD CONSTRAINT ck_record_signature_meaning_label CHECK (meaning_label IS NULL OR char_length(btrim(meaning_label)) BETWEEN 1 AND 200) NOT VALID;
ALTER TABLE app.record_signature VALIDATE CONSTRAINT ck_record_signature_meaning_label;
ALTER TABLE app.record_signature DROP CONSTRAINT IF EXISTS fk_record_signature_content_version_id;
ALTER TABLE app.record_signature ADD CONSTRAINT fk_record_signature_content_version_id FOREIGN KEY (content_version_id) REFERENCES platform.pack_content_version (id) NOT VALID;
ALTER TABLE app.record_signature VALIDATE CONSTRAINT fk_record_signature_content_version_id;
CREATE INDEX IF NOT EXISTS ix_record_signature_content_version_id ON app.record_signature (content_version_id) WHERE content_version_id IS NOT NULL;

-- ---------------------------------------------------------------- 2. app.signature
ALTER TABLE app.signature ADD COLUMN IF NOT EXISTS content_version_id uuid;
ALTER TABLE app.signature DROP CONSTRAINT IF EXISTS fk_signature_content_version_id;
ALTER TABLE app.signature ADD CONSTRAINT fk_signature_content_version_id FOREIGN KEY (content_version_id) REFERENCES platform.pack_content_version (id) NOT VALID;
ALTER TABLE app.signature VALIDATE CONSTRAINT fk_signature_content_version_id;
CREATE INDEX IF NOT EXISTS ix_signature_content_version_id ON app.signature (content_version_id) WHERE content_version_id IS NOT NULL;
