-- M232 (Run 14 round R3, clock engine glue for the refrigerant clock templates; Functional Spec Refrigerant R3 sections 2.3, 3.3 and 14
-- (C5); REF-29, REF-33, REF-34; Addendum RR12, RR13, RC2, RC5, RC16; rulings F1332, F1335). The spec's proposed number M241 is taken as
-- M232 (RC16: the next free number after M231). Additive or relaxing only: M001-M130 and M200-M231 are not edited. No new table and no data
-- change: every existing version row gets null in each new column, which every new CHECK holds.
-- Already built and NOT added here (grounding G3, spec 2.6): the kinds duration, fixed_date, capped and working_days with cap_days,
-- cap_anchor, fixed_month, fixed_day, fixed_year_offset (M046); start_event_filter and repeat_event_policy (earliest_wins | each_event) and
-- the successor next_template_id on app.clock_template (M046, M085); the pause rule pause_allowed, pause_event_code, resume_event_code,
-- pause_extends_cap (M085); the site zone and site-local start date stamped on the clock at its start (work_order_clock.site_tz_id and
-- start_local_date, M046); versions by start date (effective_from / effective_to, ux_clock_template_version_open, M046).
-- app.clock_template_version gains:
-- 1. pause_event_filter, resume_event_filter jsonb NULL (RR12, F1335): payload equality the pause or resume event must match (dotted path
--    keys, for example {"to_status": "mothballed"} on appliance_mothballed and {"direction": "add"} on refrigerant_added), so only
--    mothballing pauses, not every status change. A JSON object when set; a filter only with its event code
--    (ck_clock_template_version_pause_filters). Null keeps the as-built behaviour (every event of the code).
-- 2. variant_length integer NULL (> 0; F1332, C5): the shutdown variant length in the version's own unit (REF-40 in R4 adds the clock's
--    variant column, variant_cap_days and the action). Field only in this round.
-- 3. cap_months integer NULL (> 0; RC5, F1332): a cap counted in months (the plan completion cap), on a capped version only
--    (ck_clock_template_version_cap_months).
-- 4. length_anchor text NULL (start | second_input; F1332, SA-50): what the LENGTH counts from, so a capped clock can count its length from
--    the second input and its cap from the start (ref84.extension_cap_components). Null keeps the as-built reading: today the code
--    (ClockComputation.ComputeDue) reads cap_anchor as the length anchor and always counts the cap from the start; when length_anchor is set,
--    the length counts from it and cap_anchor names the cap's anchor (the Developer's computation change, disclosed in the report).
-- Disclosed relaxation (the M117 pattern: DROP, ADD NOT VALID, VALIDATE under the same name):
--   * ck_clock_template_version_capped (M046: kind <> 'capped' OR cap_days IS NOT NULL) becomes: a capped version carries EXACTLY ONE of
--     cap_days and cap_months. Every existing capped row has cap_days and a null cap_months, so it still holds; the only new refusal is a row
--     with both, which needs the new column.
-- The version stays frozen once published: tg_a_clock_template_version_frozen (M046) diffs every column but effective_to, so the four new
-- columns are frozen too, with no trigger change.
-- Locks: ADD COLUMN nullable (catalog only, no rewrite) and the CHECKs added NOT VALID then validated (a scan without rewrite) on
-- app.clock_template_version, a small configuration table (templates times versions per organization).

-- ---------------------------------------------------------------- 1. pause and resume payload filters (RR12, F1335)
ALTER TABLE app.clock_template_version ADD COLUMN IF NOT EXISTS pause_event_filter jsonb;
ALTER TABLE app.clock_template_version ADD COLUMN IF NOT EXISTS resume_event_filter jsonb;
ALTER TABLE app.clock_template_version ADD CONSTRAINT ck_clock_template_version_pause_filter_object CHECK (
  (pause_event_filter IS NULL OR jsonb_typeof(pause_event_filter) = 'object')
  AND (resume_event_filter IS NULL OR jsonb_typeof(resume_event_filter) = 'object')) NOT VALID;
ALTER TABLE app.clock_template_version VALIDATE CONSTRAINT ck_clock_template_version_pause_filter_object;
-- a filter narrows an event code, so it never stands alone (and so only with a pause rule, ck_clock_template_version_pause)
ALTER TABLE app.clock_template_version ADD CONSTRAINT ck_clock_template_version_pause_filters CHECK (
  (pause_event_filter IS NULL OR pause_event_code IS NOT NULL) AND (resume_event_filter IS NULL OR resume_event_code IS NOT NULL)) NOT VALID;
ALTER TABLE app.clock_template_version VALIDATE CONSTRAINT ck_clock_template_version_pause_filters;

-- ---------------------------------------------------------------- 2. shutdown variant length (F1332, C5)
ALTER TABLE app.clock_template_version ADD COLUMN IF NOT EXISTS variant_length integer;
ALTER TABLE app.clock_template_version ADD CONSTRAINT ck_clock_template_version_variant_length CHECK (variant_length IS NULL OR variant_length > 0) NOT VALID;
ALTER TABLE app.clock_template_version VALIDATE CONSTRAINT ck_clock_template_version_variant_length;

-- ---------------------------------------------------------------- 3. cap in months (RC5, F1332)
ALTER TABLE app.clock_template_version ADD COLUMN IF NOT EXISTS cap_months integer;
ALTER TABLE app.clock_template_version ADD CONSTRAINT ck_clock_template_version_cap_months CHECK (
  cap_months IS NULL OR (cap_months > 0 AND kind = 'capped')) NOT VALID;
ALTER TABLE app.clock_template_version VALIDATE CONSTRAINT ck_clock_template_version_cap_months;
-- relaxing (disclosed): a capped version carries exactly one cap, in days or in months
ALTER TABLE app.clock_template_version DROP CONSTRAINT ck_clock_template_version_capped;
ALTER TABLE app.clock_template_version ADD CONSTRAINT ck_clock_template_version_capped CHECK (
  kind <> 'capped' OR num_nonnulls(cap_days, cap_months) = 1) NOT VALID;
ALTER TABLE app.clock_template_version VALIDATE CONSTRAINT ck_clock_template_version_capped;

-- ---------------------------------------------------------------- 4. length anchor (F1332, SA-50)
ALTER TABLE app.clock_template_version ADD COLUMN IF NOT EXISTS length_anchor text;
ALTER TABLE app.clock_template_version ADD CONSTRAINT ck_clock_template_version_length_anchor CHECK (
  length_anchor IS NULL OR length_anchor IN ('start','second_input')) NOT VALID;
ALTER TABLE app.clock_template_version VALIDATE CONSTRAINT ck_clock_template_version_length_anchor;
