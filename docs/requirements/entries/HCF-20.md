---
id: HCF-20
title: "The 10-hour limit is pack data, compared as strictly more than; licensee limits"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Must
phase: run13b
slice: "F6"
round: "R2"
status: Resolved
source: "F6 file row HCF-20 (H-C); grounding G3 (HCF-20); Addendum HR6, HR7"
tag: PARTIAL
decisions: ["HR1", "HR6", "HR7", "HR8", "HR16", "RS (strict comparison and longer-limit rule)"]
owner-overlap: "HCF-21 (warning and escalation read the same template), HCF-25 (elapsed and over-limit arithmetic), HCF-19 (snapshot fields), HCF-07 and HCF-08 (R1: structure not standards, release gate)"
screens: ["healthcare/impairments/:id (limit and snapshot)", "healthcare/settings (internal limit)"]
components: ["clock template healthcare.impairment_limit", "clock_template_version.breach_strict (M270)", "HourClockSweep strict comparison", "pack_settings healthcare.internal_limit_hours (protected, M213)", "snapshot fields limit_hours_applied, internal_limit_hours"]
---

# HCF-20 - The 10-hour limit

## Requirement

**The 10-hour threshold is pack data.** The pack content holds: threshold = 10 hours, comparison = "more than", source = 482.41(b)(8), effective date to be confirmed (release gate HCF-07). The licensee may set a SHORTER internal limit for warnings. A LONGER limit than the source value needs a recorded reason and approval and is shown on the record. Acceptance (F6): given a start at 08:00, when the end is 18:00 exactly, then the record is not flagged over the limit; when the end is 18:01, then it is flagged. Priority: Must (Pack-1). Source: 482.41(b)(8) as quoted in F6; PLT-37, PMS-13. Open question: does a series of short shutdowns of the same system count together (the source is silent; not modelled, HD2).

## Grounding

Tag: PARTIAL. REUSE the hour clock template, citation gate and pack settings with second-administrator approval. NET-NEW the strict flag and the snapshot.

- A pack clock template accepts `unit hours` (`Work/PackClockReviewTemplates.cs:50-52`, Run 13 FLT-49); a regulated one needs hard maximum, citation and effective date (`:23-25`). Precedent: `fleet.roadside_copy_delivery`, `unit hours, value 24`, `hard_max_months 1`, `hard_max_action warn`, `extension_max_count 0` (`Packs.Content/fleet/fleet.pack.json:3550-3566`).
- Due = start + real hours, caller-supplied start (`Work.Contracts/ClockRun9Contracts.cs:68-86`; `Work/SubjectClockPorts.cs:44-55`), so the clock starts from occurred-at.
- Reads are strict (`now > at`, `Work/DeadlineClocksRun9.cs:727`) BUT the sweep breaches on `now >= due` (`Work/HourClockSweep.cs:86`). "More than 10 hours" means exactly 10:00:00 is not over, so the sweep needs a per-template strict flag; existing clocks keep their behaviour.
- Licensee values: `pack_settings {key,label,type,default,min,max,verb,protected,citation}` stored in `app.pack_site_setting`, draft then a second administrator approves, never the drafter (`M213`, `Data/PackSettingReads.cs:13`).
- The 10 must have ONE owner (HR6): the template. It is not copied into `ruleSets` or a calculation parameter set.

## Design

- Content: `clock_templates` item `healthcare.impairment_limit`: regulated, hours, value 10, `hard_max_months 1`, `hard_max_action warn`, `extension_max_count 0` (a regulated limit cannot be extended), `breach_strict true`, `counting_status unverified`, citation "42 CFR 482.41(b)(8)" and the effective date the HCF-07 gate records. The citation is the only place the clause appears (tripwire).
- Code: M270 adds `breach_strict` (default false); the sweep compares `now > due` for a strict template (spec 3.4). Over-limit is computed from the stored start and end instants (HCF-25), never from server receipt time, in whole seconds: 10:00:00 not over, 10:00:01 over, 10:01 over. Display truncates to minutes (10h 0m can show beside the flag; Ruling for Owner).
- Settings: `healthcare.internal_limit_hours` is protected (no default). A shorter value moves only the internal early warning (HCF-21 job); a longer value moves only the internal warning, never the regulated flag, and needs a mandatory reason plus second-administrator approval; the record snapshots `limit_hours_applied` (10), `internal_limit_hours`, `internal_limit_reason`, `internal_limit_setting_id` at creation and shows them. A later setting change never changes an open record.
- A change of the template value by a pack content update never changes an open clock (it keeps its version row, `PackClockReviewTemplates.cs:399-423`).
- AI and rules cannot change the setting or the template (protected setting, rule-set freeze, actor guard).

## SME lens notes

AI persona lenses, not experts. Life-safety lens: the source value is quoted from the CFR copy retrieved 2026-10-30 and is data with a citation, not a hard-coded rule [SME]. Planner lens: a licensee that wants a longer internal limit must say why, and the surveyor view must show it [SME]. The effective date is not stated in the collected text; the release gate closes that, not code.

## Acceptance

### HCF-20-AC1: exactly 10 hours is not over; 10 hours 1 minute is over
- **Given** a record with `start_at` 2027-06-15 08:00 America/Chicago and limit 10 hours (template value)
- **When** the restoration is entered at 18:00:00, and on a second record with the same start at 18:01:00
- **Then** the first shows elapsed 36000 s, `over_limit` false, no breach and no escalation; the second shows elapsed 36060 s, `over_limit` true, the clock is breached at the next sweep, and the board marks it "over limit"

### HCF-20-AC2: one second over is over (literal "more than")
- **Given** an open record started 2027-06-15 08:00
- **When** the board is read at 18:00:00 and at 18:00:01
- **Then** at 18:00:00 `over_limit` is false and at 18:00:01 it is true (computed at read from instants, not the stored status), the elapsed display shows 10 hours 0 minutes in both, and the flag is the only difference

### HCF-20-AC3: a longer internal limit never moves the regulated flag
- **Given** Tom Becker proposes `healthcare.internal_limit_hours` 12 with reason "Our written procedure sets 12"; Ravi Menon (a second administrator) approves
- **When** a record is opened afterward and runs 10 hours 30 minutes
- **Then** the record shows `limit_hours_applied` 10 and `internal_limit_hours` 12 with the reason, `over_limit` is true at 10h30m, `internal_limit_passed` is false until 12 hours, and the drafter cannot approve his own setting (403)

### HCF-20-AC4: existing clocks keep their behaviour; the template is not copied (negative)
- **Given** the Fleet clock `fleet.roadside_copy_delivery` and a Run 14 hour clock, both with `breach_strict` false
- **When** the sweep runs with now exactly equal to each due instant, and structural tests scan the pack content
- **Then** both older clocks breach at `now >= due` as before, and the number 10 appears for this limit only inside the clock template item (no copy in `ruleSets`, settings defaults or a calculation parameter set)

### HCF-20-AC5: setting cannot be changed by a rule, AI or the other organization
- **Given** an automation rule, an AI caller and Nadia Cole of Bravo
- **When** each tries to draft or approve `healthcare.internal_limit_hours` for Alpha's North Campus
- **Then** the rule and AI are refused (403, actor audited), Nadia gets 404 (same body as an unknown setting), and nothing changes; control: Tom Becker drafting for Alpha gets 200

## Build notes (Run 13b R2)

Resolved in round R2 (commits 95521796 red-first tests, 8bdbb7ac code, and the R2 close commit with the QA-R2 defect fixes D1 to D7 and M260); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR2*Tests.cs, Tests.Structural/Run13bRoundR2Tests.cs and Tests.Unit ImpairmentElapsedMathTests. Forks F1525 to F1548 in the run status file.
