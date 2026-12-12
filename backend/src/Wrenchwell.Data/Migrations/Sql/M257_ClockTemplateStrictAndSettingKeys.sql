-- M257 (Run 13b round R2, the strict breach and the setting keys of a clock template version; HCF-20, HCF-21). Additive and relaxing only:
-- M001-M130 and M200-M256 are not edited. No new table, no data change: every existing version row gets breach_strict false and null
-- setting keys, which keeps its behaviour as built.
-- 1. app.clock_template_version gains:
--    breach_strict boolean NOT NULL DEFAULT false: a strict version breaches only after its due (now > due; the others keep now >= due) (HCF-20, HR6);
--    warn_lead_setting, recipient_setting, escalation_recipient_setting text NULL: the organization setting key a version reads for its
--    warning lead, its recipients and its escalation recipients (HCF-21). A key is a lower-case dotted code of 1 to 120 characters
--    (ck_clock_template_version_warn_lead_setting, ck_clock_template_version_recipient_setting,
--    ck_clock_template_version_escalation_recipient_setting).
-- 2. ck_clock_template_version_hour_arrays (M085) is replaced by two checks with the same NULL semantics (no NULL element):
--    ck_clock_template_version_warn_lead_hours (every element > 0, as today) and ck_clock_template_version_escalation_hours (every element
--    >= 0: RELAXING, disclosed; a zero offset is the escalation AT the limit). Every existing row holds both (it held the stricter one).
-- The version stays frozen once published: tg_a_clock_template_version_frozen (M046) diffs every column but effective_to, so the four new
-- columns are frozen too, with no trigger change.
-- Re-runnable: ADD COLUMN IF NOT EXISTS, and every CHECK is dropped IF EXISTS before it is added.
-- Locks: ADD COLUMN nullable, or NOT NULL with a constant default, is catalog only (no rewrite); the CHECKs are added NOT VALID (a short
-- ACCESS EXCLUSIVE lock, no scan) and validated after (a scan without rewrite under SHARE UPDATE EXCLUSIVE) on app.clock_template_version, a
-- small configuration table.

-- ---------------------------------------------------------------- 1. breach_strict and the setting keys
ALTER TABLE app.clock_template_version ADD COLUMN IF NOT EXISTS breach_strict boolean DEFAULT false NOT NULL;
ALTER TABLE app.clock_template_version ADD COLUMN IF NOT EXISTS warn_lead_setting text;
ALTER TABLE app.clock_template_version ADD COLUMN IF NOT EXISTS recipient_setting text;
ALTER TABLE app.clock_template_version ADD COLUMN IF NOT EXISTS escalation_recipient_setting text;

ALTER TABLE app.clock_template_version DROP CONSTRAINT IF EXISTS ck_clock_template_version_warn_lead_setting;
ALTER TABLE app.clock_template_version ADD CONSTRAINT ck_clock_template_version_warn_lead_setting CHECK (
  warn_lead_setting IS NULL OR (char_length(warn_lead_setting) BETWEEN 1 AND 120 AND warn_lead_setting ~ '^[a-z][a-z0-9_.]{0,119}$')) NOT VALID;
ALTER TABLE app.clock_template_version VALIDATE CONSTRAINT ck_clock_template_version_warn_lead_setting;

ALTER TABLE app.clock_template_version DROP CONSTRAINT IF EXISTS ck_clock_template_version_recipient_setting;
ALTER TABLE app.clock_template_version ADD CONSTRAINT ck_clock_template_version_recipient_setting CHECK (
  recipient_setting IS NULL OR (char_length(recipient_setting) BETWEEN 1 AND 120 AND recipient_setting ~ '^[a-z][a-z0-9_.]{0,119}$')) NOT VALID;
ALTER TABLE app.clock_template_version VALIDATE CONSTRAINT ck_clock_template_version_recipient_setting;

ALTER TABLE app.clock_template_version DROP CONSTRAINT IF EXISTS ck_clock_template_version_escalation_recipient_setting;
ALTER TABLE app.clock_template_version ADD CONSTRAINT ck_clock_template_version_escalation_recipient_setting CHECK (
  escalation_recipient_setting IS NULL
  OR (char_length(escalation_recipient_setting) BETWEEN 1 AND 120 AND escalation_recipient_setting ~ '^[a-z][a-z0-9_.]{0,119}$')) NOT VALID;
ALTER TABLE app.clock_template_version VALIDATE CONSTRAINT ck_clock_template_version_escalation_recipient_setting;

-- ---------------------------------------------------------------- 2. the hour arrays (escalation relaxed to >= 0)
ALTER TABLE app.clock_template_version DROP CONSTRAINT IF EXISTS ck_clock_template_version_hour_arrays;
ALTER TABLE app.clock_template_version DROP CONSTRAINT IF EXISTS ck_clock_template_version_warn_lead_hours;
ALTER TABLE app.clock_template_version ADD CONSTRAINT ck_clock_template_version_warn_lead_hours CHECK (
  array_position(warn_lead_hours, NULL) IS NULL AND 0 < ALL (warn_lead_hours)) NOT VALID;
ALTER TABLE app.clock_template_version VALIDATE CONSTRAINT ck_clock_template_version_warn_lead_hours;
ALTER TABLE app.clock_template_version DROP CONSTRAINT IF EXISTS ck_clock_template_version_escalation_hours;
ALTER TABLE app.clock_template_version ADD CONSTRAINT ck_clock_template_version_escalation_hours CHECK (
  array_position(escalation_hours, NULL) IS NULL AND 0 <= ALL (escalation_hours)) NOT VALID;
ALTER TABLE app.clock_template_version VALIDATE CONSTRAINT ck_clock_template_version_escalation_hours;
