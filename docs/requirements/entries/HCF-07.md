---
id: HCF-07
title: "Pack rules are data, with release gates"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Must
phase: run13b
slice: "F6"
round: "R1"
status: Resolved
source: "F6 file row HCF-07 (PLT-37, PLT-12; REG [V] 482.41(e)(1); SME:WF, PN); grounding G1 (HCF-07); Addendum HR1"
tag: REUSE
decisions: ["HR1", "RC1", "RR4", "S4"]
owner-overlap: "HCF-06 (notice version), HCF-20 (hour clock value in the clock template, R2), HCF-39 (retention keep, R4)"
screens: ["Packs admin (admin/config/packs: unverified chip, adopt preview and Adopt action, as built)"]
components: ["healthcare.pack.json metadata block", "PackContentLoader (as built)", "PackContentAdoptService (as built)", "PackLegalStops.Weakened (as built)"]
---

# HCF-07 - Pack rules are data, with release gates

## Requirement

Every template, checklist, threshold, notice and retention default carries a version, a source citation and an effective date; a record keeps the version it was made under; an update never changes an open impairment or open clock silently. Three release gates are process, closed before the pack ships: read the current official e-CFR text of 482.41 and record what changed since the 2026-10-30 mirror copy; confirm with the customer's life-safety officer which NFPA editions apply; a real healthcare practitioner reviews F6.

Priority (F6): Must (Pack-1).

## Grounding

Tag: REUSE. The three gates are process, not product features.
- Metadata `version, citation, effectiveFrom, effectiveTo?, releasedOn, summary`, `contentStatus` unverified|verified (verified requires `gateRecord`), `unverifiedReason`, `strictCitations`, `starterLabel` (`Packs.Contracts/PackManifestValidation.cs:116-131`). Stored in `platform.pack_content_version` by `PackContentLoader.WriteAsync`.
- A record keeps its version: layouts by `layout_version`, clock templates by `clock_template_version`, notices by effective date; switch-on pins the content version (`PackSwitchService`, `Data/PackContentPins.cs`).
- Adopt built (Run 14): `Config/PackContentAdoptService.cs` (never moves a running clock, lists open regulated clocks, audit `config.pack_content.adopted`); routes `GET /packs/{id}/content/adopt-preview`, `POST /packs/{id}/content/adopt`.
- A later version cannot weaken a legal stop: `PackLegalStops.Weakened` (`PackContentLoader.cs:187`); this protects the R2 10-hour value across versions.
- Same version with other bytes is refused `pack_content_changed_in_place` (`PackContentLoader.cs:172`).
- Gap in product: none.

## Design

- One cumulative file `healthcare/healthcare.pack.json`, version 1.0.0 (Run 14 RC1: later rounds raise the version, never edit in place). Deviation from G2: its separate `healthcare_life_safety.pack.json` is NOT used, because `platform.pack_content_version` is unique on (pack_id, version), so one file per version.
- `contentStatus: "unverified"`; `unverifiedReason` names the three gates and the unread sources; never `verified` without a truthful `gateRecord`.
- `strictCitations: true`; `starterLabel` a Healthcare label with no claim word; every `starter: true` object repeats it.
- Pack content is DATA on the Module K hooks. No migration, no new route.
- Tests (red-first): content loads as unverified; same version with other bytes refused; adopt while a test-planted regulated Healthcare clock is open leaves the clock unchanged and lists it (Run 14 adopt harness); a version that weakens a hard maximum is refused.

## Acceptance

### HCF-07-AC1: content ships versioned and unverified
- **Given** the loader reads `healthcare/healthcare.pack.json` v1.0.0
- **When** it writes `platform.pack_content_version`
- **Then** one row exists with version 1.0.0, status `unverified`, a citation, an effective date and an `unverifiedReason` naming all three gates; the admin screen shows the unverified chip

### HCF-07-AC2: switch-on pins the version; a later version does not move an open record
- **Given** Alpha switched the pack on at v1.0.0 and an open pack record made under layout version 1
- **When** v1.0.1 (layout version 2) is loaded and an administrator calls `POST /packs/{id}/content/adopt`
- **Then** version 2 applies to new records only; the open record keeps layout version 1; one `config.pack_content.adopted` row is written

### HCF-07-AC3: in-place change refused (negative)
- **Given** v1.0.0 already loaded
- **When** the same version is presented with changed bytes
- **Then** the loader refuses with `pack_content_changed_in_place` and stores nothing

### HCF-07-AC4: adopt is tenant-scoped (cross-org control)
- **Given** Alpha has the pack on and Bravo does not
- **When** a Bravo administrator calls `GET /packs/{Alpha pack row id}/content/adopt-preview`
- **Then** 404 with the same body as an unknown id; control: the Alpha administrator gets 200

### HCF-07-AC5: adopt replay
- **Given** an adopt for v1.0.1 succeeded
- **When** the same call is sent twice more
- **Then** both return 200 "already current" and write no new audit row

## Deferred

The three release gates stay human-owned. "Who owns the content update when NFPA editions change" stays an open question.

## Build notes (Run 13b R1)

Resolved in round R1 (commits 6e3a6010 tests, 74efb2c6 code and the R1 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR1*Tests.cs and Tests.Structural/Run13bRoundR1Tests.cs, HealthcarePackStructureOnlyTests.cs.
