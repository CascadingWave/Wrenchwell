-- M023 (round R5, meters): what the PDM lacks for AST-22 / PLT-34. Additive only.
-- 1. rollover_value: the value at which a cumulative meter's register wraps to zero (an odometer at 999,999.9, an hour
--    meter at 99,999). A cumulative reading below its predecessor that fits a wrap past this value is a rollover (a new
--    epoch with reason 'rollover'), not a decrease. Null means the register size is unknown; every decrease then needs a reason.
-- 2. ix_meter_reading_source_ref: idempotency lookup by the client-supplied key (source_ref) whatever the observed time,
--    so a replay with a different payload under the same key is found and refused (409).
ALTER TABLE app.meter ADD COLUMN rollover_value numeric(20,6);
ALTER TABLE app.meter ADD CONSTRAINT ck_meter_rollover_value CHECK (rollover_value IS NULL OR (rollover_value > 0 AND kind = 'cumulative'));
CREATE INDEX ix_meter_reading_source_ref ON app.meter_reading (org_id, meter_id, source_ref);
