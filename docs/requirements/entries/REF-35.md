---
id: REF-35
title: "Version handling: a clock keeps the content version in force on its start-event date"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R3"
status: Resolved
source: "F5 file row REF-35 (PMS-21; PLT-37; PR03 6.11); grounding G3 (REF-35); Addendum RR4, RR12"
tag: REUSE
decisions: ["RR4", "RR12", "RR13"]
owner-overlap: "REF-02 (R1: content versions and the adopt action), REF-29 (new versions from changed content), REF-06 (R1: a retrofit changes the rule set: a new chain, not a version change), REF-73 (R7: approving a migration)"
screens: ["Pack adopt confirmation (R1) with impact preview", "Appliance clocks panel (version and effective date)", "Clock version-change dialog (as built)"]
components: ["ClockTemplateService.VersionForStartAsync (built)", "POST /clocks/instances/{id}/version-changes (built)", "ClockTemplateImpactService", "GET /clocks/templates/{code}/impact", "POST /packs/{id}/content/adopt (R1)"]
---

# REF-35 - Version handling

## Requirement

A clock records the **content version and effective date in force on its start-event date** (not on the date someone created it). Running clocks keep that version. A content update does not alter them. Moving a running clock to a newer version is an **approved, logged action** showing the old and new due dates side by side.

Priority (F5 file): Must (Pack-1)

Source (F5 file): PMS-21; PLT-37; PR03 6.11; SME:CL, PN

Open question (F5 file): PMS-21 says "created under"; this pack needs "in force on the start date" (CG3)

## Grounding

Tag: REUSE. CG3 is stale: version selection by start date is built (Run 9 PEN-05).

- `ClockTemplateService.VersionForStartAsync` (`:192-201`) picks the version with `EffectiveFrom <= startLocal <= EffectiveTo`, 409 `clk_not_effective` otherwise; `CreateClockAsync` calls it with the site-local START date and writes "Template version N, in force on the start date" (`DeadlineClocksRun9.cs:~100`).
- A late entry keeps v1 because the version is resolved from the start date; `late_entry` is set when `now - startAt > clocks.engine late_entry_minutes` (`:~120`).
- Moving a running clock: propose, approve or reject by another person, view with `DueBefore`, `DueAfter`, `Shortens` (`DeadlineClocksRun9.cs:332-453`, routes `ClockEndpoints.cs:62-70`).
- F5-REF-35-1: the change is within one template (`ToVersionId`); a rule-set change (retrofit, REF-06) is a new chain.
- F5-REF-35-2: content materialized at switch-on is pinned to the version at switch-on (G1 F5-REF-02-2); `POST /packs/{id}/content/adopt` (R1, RR4) re-runs the observers. The provisioner must publish a NEW version for a changed code (REF-29) or adopt does nothing for clocks.
- F5-REF-35-3: "approve a clock migration" (REF-73) maps to `clocks.administer` to propose and a different person to decide; a pack verb is optional.

## Design

- Content only for the selection rule; test it with the F5 dates.
- Effect of the adopt action (RR4): adopt adds new template versions effective from their dates (REF-29), changes no running clock, lists clocks for which a newer version exists with old and new due dates side by side through `GET /clocks/templates/{code}/impact?toVersion=` (read, `clocks.view`, read-only, no audit row). Moving a clock stays the existing propose and decide flow; adopt never moves one.
- Start before the first effective version is refused with a trace (REF-30, `clocks.clock.start_refused` reason `not_effective`).
- Audit: `clocks.template.version_added`, `clocks.versionchange.*` as built, `config.pack_content.adopted` (R1).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Priya (admin lens) [SME]: never migrate a running clock for me; show me both dates and let two people decide [INF].
- Colette (counsel lens) [SME]: a rule change that shortens a period may require the shorter period for open clocks; counsel decides, the pack must not decide silently [INF, U].

## Acceptance

### REF-35-AC1: version by start date (source acceptance)
- **Given** template `ref84.repair` with version 1 (30 days, effective 2026-01-01) and version 2 (25 days, effective 2027-07-01; test content)
- **When** clocks are started with start dates 15 Jun 2027, 2 Jul 2027, and a late entry created on 5 Jul 2027 for a 15 Jun 2027 addition
- **Then** the first clock uses version 1 (due 15 Jul 2027), the second uses version 2 (due 27 Jul 2027), and the late entry uses version 1 (due 15 Jul 2027) and is flagged late

### REF-35-AC2: a content update does not alter running clocks
- **Given** the 15 Jun 2027 clock on version 1
- **When** Dana Whitfield adopts content v2 on 5 Jul 2027
- **Then** the clock keeps version 1 and its due date; the adopt result lists the clock under "could move" with due before 15 Jul 2027 and after 10 Jul 2027 (shortens true) and moves nothing

### REF-35-AC3: moving a clock is approved by a second person and logged
- **Given** the impact list above
- **When** Dana proposes the move of that clock and, in a second request, the same Dana tries to decide it, then Hannah Pruitt (a different person with `clocks.administer`) decides
- **Then** Dana's own decision is refused (409, another person must decide); Hannah's approval moves the clock, `clocks.versionchange.*` rows show old and new due and `accept_shortening`, and the old version stays on the record

### REF-35-AC4: a start before any effective version is refused with a trace
- **Given** version 1 effective 2026-01-01
- **When** an exceeding run for an addition dated 15 Dec 2025 starts
- **Then** no clock is created and `clocks.clock.start_refused` (reason `not_effective`) is written once

### REF-35-AC5: permission and cross-organization (negative)
- **Given** a technician without `clocks.administer` and a Bravo administrator
- **When** each calls `POST /clocks/instances/{Alpha clock}/version-changes` and `GET /clocks/templates/ref84.repair/impact`
- **Then** the technician gets 403, Bravo gets 404 on both, an Alpha administrator gets 200 and 201 (NC1, NC2); a rule or AI session cannot propose or decide a move (403)

### REF-35-AC6: replay and concurrency
- **Given** the adopt action repeated and two proposals for the same clock sent together
- **When** processed
- **Then** one new template version exists; the clock has one open proposal (the second request is refused 409 while the first waits, never a 5xx, with no duplicate audit row)

> Amended 2026-11-24 (Orchestrator standing ruling 15:28, F1400, RS): the built flow refuses a second proposal with 409 instead of answering with the first; conservative, no second silent path. Disclosed deviation from the original wording "the second request returns the first".

## Deferred

A pack verb for approving a migration (REF-73, R7) if `clocks.administer` proves too broad. Moving whole chains on a rule-set change is a new chain (REF-06), not built here.
