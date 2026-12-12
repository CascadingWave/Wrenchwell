---
id: FDA-02
title: "Pack content is data (version, citation, effective date)"
module: "Pack D Food (FDA)"
priority: Must
phase: run15
slice: "F2"
round: "R5"
status: Resolved
source: "F2 file row FDA-02 (F2.1); grounding G4 (FDA-02); Addendum PD25"
tag: REUSE
decisions: ["PD25", "PD24", "FD1", "PLT-37", "S-series content loader"]
owner-overlap: "FDA-01 (notice), FDA-03 (adopt diff), FDA-04 (wording), R6 to R8 (later content versions of the same file)"
screens: ["settings/packs (content versions)"]
components: ["food/food.pack.json (cumulative 1.0.0)", "PackManifestValidation strictCitations", "PackContentAdoptService AppliedKeys", "FoodPackStructureOnlyTests"]
---

# FDA-02 - Pack content is data

## Requirement

**Pack content is data.** Checklist templates, record types, deadline clocks, retention defaults and report definitions each carry a version, a source citation (for example "21 CFR 117.40(f)") and an effective date, and update without a code release. A running clock keeps the content version it started under. Installed mode imports a signed content file. Acceptance (F2): an update that changes a citation or default creates a new version; earlier versions stay; clocks started earlier keep their version until an admin approves a logged migration. Priority: Must (Pack-1).

## Grounding

Tag: REUSE. Source: G4 FDA-02, re-verified.

- Content meta `version, citation, effectiveFrom, releasedOn, contentStatus, unverifiedReason, strictCitations, starterLabel` (`Config/PackContentAdoptService.cs` MetaKeys, :33-34; `Packs.Contracts/PackManifestValidation.cs:137` for `strictCitations`, :241 for the citation rule); `strictCitations true` makes a citation (or "none stated") mandatory on every item of every list key.
- A new version is a new content row; the switch pins a version; open regulated clocks keep their start-date template version on an adopt (adopt lists them). Signed content import is built (Run 12 S2).
- `AppliedKeys` (`PackContentAdoptService.cs:28`) excludes `checklist_templates`, `flag_definitions`, `custom_fields`, `record_layouts`: a later Food version that changes them is previewed but "not yet applied" (:166). PD25 widens it (built under FDA-03).
- The pack ships no number from the source: no interval, tolerance or frequency (G4 premise 4); the Healthcare structure test is the model.

## Design

- Cumulative `food.pack.json` 1.0.0, `strictCitations true`, `contentStatus unverified` with `unverifiedReason` (persona reading of the source; sections not read listed), every item with `citation` (for example "21 CFR 117.40(a)(2); counsel to confirm") or "none stated". The retention default belongs to FDA-49 (R8), not this file version.
- Food 1.0.0 must be right at first install for R5 keys because the adopt path applies additions only (spec 3.4).
- `FoodPackStructureOnlyTests` (spec 11): frequency keys absent, strings under 400 characters, starter label present, every item cited.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Records lens (Walter Fontaine persona): a citation without an effective date is half a record; both must travel with the item [SME]. Calibration lens (Anil Raman persona): not applicable to this row; no number ships [SME].

## Acceptance

### FDA-02-AC1: every item carries a citation and the file carries a version
- **Given** the shipped `food.pack.json` 1.0.0
- **When** the loader validates it and the structure test scans it
- **Then** every item of every list key has `citation` or "none stated", the content has `version`, `effectiveFrom` and `contentStatus unverified` with a reason, and a planted item without a citation fails the load

### FDA-02-AC2: no frequency, tolerance or standards text ships (negative)
- **Given** the shipped file and a planted copy with a `hard_max_value` key, an `interval_days` key and a string naming a Part 117 section outside `citation`
- **When** the structure test and the loader tripwire run
- **Then** the shipped file passes, each planted copy fails with a message naming the key or path, and no shipped property names an interval, a hard maximum or a frequency

### FDA-02-AC3: a published version is immutable and a newer version keeps the earlier
- **Given** Food 1.0.0 loaded and a copy with the same version 1.0.0 but a changed citation
- **When** the loader runs on the copy, then on a copy numbered 1.0.1
- **Then** the first is refused (same version, different hash), the second creates a new version row, version 1.0.0 stays readable, and a switch pinned to 1.0.0 stays pinned until a person adopts 1.0.1

### FDA-02-AC4: tenant isolation of content pins with a control
- **Given** Alpha pinned to 1.0.0, Bravo (Nadia Cole, administrator) not switched on
- **When** Nadia lists or adopts content for Alpha's pack scope
- **Then** 404 with the same body, nothing changes; control: Alpha's administrator lists the versions, 200

## Resolution (Run 15 R5)
Resolved in the Run 15 R5 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R5 STOP IDLE); evidence: tests FDA02_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
