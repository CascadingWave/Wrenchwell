-- M238 (Run 14 round R4, the cap of the shutdown variant; Functional Spec Refrigerant R4 sections 2.1 (clock_templates variants), 2.4
-- (M252) and 3.3; REF-40, REF-46; Addendum RR12, RC16). The spec's proposed number M252 is taken as M238 (RC16). Additive only:
-- M001-M130 and M200-M237 are not edited. No new table, no data change (every existing version row gets null, which the CHECK holds).
-- app.clock_template_version gains variant_cap_days integer NULL: the cap in days that applies when a clock runs the shutdown variant
-- (the content variants item's cap_days); greater than 0 and only on a version that has a variant (variant_length, M232, is set)
-- (ck_clock_template_version_variant_cap_days). R4 does NOT add variant_length (R3 did). No number from the sources is in this file: the
-- values are template content.
-- The version stays frozen once published: tg_a_clock_template_version_frozen (M046) diffs every column but effective_to, so the new column
-- is frozen too, with no trigger change.
-- Locks: ADD COLUMN nullable (catalog only, no rewrite) and the CHECK added NOT VALID then validated (a scan without rewrite) on
-- app.clock_template_version, a small configuration table.

ALTER TABLE app.clock_template_version ADD COLUMN variant_cap_days integer;
ALTER TABLE app.clock_template_version ADD CONSTRAINT ck_clock_template_version_variant_cap_days CHECK (
  variant_cap_days IS NULL OR (variant_cap_days > 0 AND variant_length IS NOT NULL)) NOT VALID;
ALTER TABLE app.clock_template_version VALIDATE CONSTRAINT ck_clock_template_version_variant_cap_days;
