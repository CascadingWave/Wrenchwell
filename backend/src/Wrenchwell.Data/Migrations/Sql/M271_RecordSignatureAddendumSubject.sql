-- M271 (Run 15 round R4, the optional signature of a pack record addendum; Functional Spec Pack D R4 sections 3.1, 4.4 and 10 (proposed
-- M291); REC-50 / RC11, R1 pointer for REC-11; Addendum RC3 (orchestrator), PD31, fork F1600: the next free number). Additive or relaxing
-- only: M001-M130 and M200-M270 are not edited.
-- app.record_signature gains pack_record_addendum_id (nullable; FK to app.pack_record_addendum of the same organization): a signature can
-- name a pack addendum as its subject. subject_kind widened to the five subjects (full list restated: pack_record, certification,
-- work_order_permit, document_revision, pack_record_addendum); ck_record_signature_subject re-created for exactly one subject column over
-- the five (the four earlier branches unchanged apart from the new column being null; an addendum signature has no slot: one signer, no
-- slot sequence for addenda, RS-6). One signature per addendum (ux_record_signature_pack_record_addendum: a replay or a race stores one row,
-- the other 23505). The signer of an addendum is the person who wrote it (tg_c_record_signature_addendum, BEFORE INSERT, WW001
-- ck_record_signature_addendum_signer; a trigger because it reads the addendum row; runs as the caller under RLS).
-- Link direction: the signature names the addendum (the addendum is inserted first, then its signature, one transaction). The existing
-- app.pack_record_addendum.signature_id (M089, nullable, no FK) is NOT touched: the addendum table is insert-only and stays as it is, and no
-- FK is added to it.
-- Unchanged: tg_a_record_signature_frozen (update/delete refused), tg_a_record_signature_signer, tg_b_record_signature_signed_at,
-- tg_reject_truncate and the grants (SELECT, INSERT): the table stays append-only.
-- Locks: ALTER TABLE ADD COLUMN (nullable, no default: catalog-only, no rewrite); the two CHECKs are dropped and re-added NOT VALID, then
-- validated (a scan under SHARE UPDATE EXCLUSIVE); the FK is added NOT VALID then validated the same way; one new partial unique index
-- (CREATE INDEX takes SHARE on app.record_signature for the build; the table is small and append-only, flagged at Gate 3 for production
-- sizes); one new trigger and function. The ACCESS EXCLUSIVE of the ALTERs is held only for the catalog changes.

ALTER TABLE app.record_signature ADD COLUMN pack_record_addendum_id uuid;
ALTER TABLE app.record_signature DROP CONSTRAINT ck_record_signature_subject_kind;
ALTER TABLE app.record_signature ADD CONSTRAINT ck_record_signature_subject_kind CHECK (subject_kind IN ('pack_record','certification','work_order_permit','document_revision','pack_record_addendum')) NOT VALID;
ALTER TABLE app.record_signature VALIDATE CONSTRAINT ck_record_signature_subject_kind;
ALTER TABLE app.record_signature DROP CONSTRAINT ck_record_signature_subject;
ALTER TABLE app.record_signature ADD CONSTRAINT ck_record_signature_subject CHECK (
  (subject_kind = 'pack_record' AND pack_record_id IS NOT NULL AND certification_id IS NULL AND work_order_permit_id IS NULL AND document_revision_id IS NULL AND pack_record_addendum_id IS NULL)
  OR (subject_kind = 'certification' AND certification_id IS NOT NULL AND pack_record_id IS NULL AND work_order_permit_id IS NULL AND document_revision_id IS NULL AND pack_record_addendum_id IS NULL)
  OR (subject_kind = 'work_order_permit' AND work_order_permit_id IS NOT NULL AND slot_no IS NOT NULL AND pack_record_id IS NULL AND certification_id IS NULL AND document_revision_id IS NULL AND pack_record_addendum_id IS NULL)
  OR (subject_kind = 'document_revision' AND document_revision_id IS NOT NULL AND pack_record_id IS NULL AND certification_id IS NULL AND work_order_permit_id IS NULL AND pack_record_addendum_id IS NULL)
  OR (subject_kind = 'pack_record_addendum' AND pack_record_addendum_id IS NOT NULL AND slot_no IS NULL AND pack_record_id IS NULL AND certification_id IS NULL AND work_order_permit_id IS NULL AND document_revision_id IS NULL)) NOT VALID;
ALTER TABLE app.record_signature VALIDATE CONSTRAINT ck_record_signature_subject;
ALTER TABLE app.record_signature ADD CONSTRAINT fk_record_signature_pack_record_addendum_id FOREIGN KEY (org_id, pack_record_addendum_id) REFERENCES app.pack_record_addendum (org_id, id) NOT VALID;
ALTER TABLE app.record_signature VALIDATE CONSTRAINT fk_record_signature_pack_record_addendum_id;
-- one signature per addendum (one signer); serves the FK
CREATE UNIQUE INDEX ux_record_signature_pack_record_addendum ON app.record_signature (org_id, pack_record_addendum_id) WHERE pack_record_addendum_id IS NOT NULL;

-- the signer of an addendum is the person who wrote it
CREATE FUNCTION app.tg_record_signature_addendum() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.pack_record_addendum_id IS NULL THEN
    RETURN NEW;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM app.pack_record_addendum a
                 WHERE a.org_id = NEW.org_id AND a.id = NEW.pack_record_addendum_id AND a.created_by = NEW.signer_user_id) THEN
    RAISE EXCEPTION 'record signature %: an addendum is signed only by the person who wrote it', NEW.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_record_signature_addendum_signer';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_c_record_signature_addendum BEFORE INSERT ON app.record_signature FOR EACH ROW EXECUTE FUNCTION app.tg_record_signature_addendum();
