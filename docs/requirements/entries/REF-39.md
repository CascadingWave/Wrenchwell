---
id: REF-39
title: "Clock display and audit: every field, and two taps to the start transaction and calculation"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R4"
status: Resolved
source: "F5 file row REF-39 (F5-REF-39-1..2); grounding G3 (REF-39)"
tag: PARTIAL
decisions: ["RR12", "RR13", "RR3"]
owner-overlap: "PMS-21, PLT-22 (audit), REF-32 and REF-35 (R3: time zone, versions), REF-40 (variant), REF-36 (corrections), REF-46 (extensions)"
screens: ["refrigerant/exceedances/:id (clocks panel)", "Clock panel (existing, work orders)"]
components: ["DeadlineClockView (additive fields)", "GET /clocks/instances/{id}", "GET /refrigerant/exceedances/{id}", "Angular clocks panel for pack record clocks"]
---

# REF-39 - Clock display and audit

## Requirement

**Clock display and audit.** Every clock shows: start event and date; time zone; content version; length and variant; due date; days left; pause history; extension history; parent and child links; and every change with actor type and reason. Acceptance (F5): from one clock a user can open the start transaction and the calculation that created it in two taps.

Priority: Must (Pack-1). Source (F5): PMS-21; PLT-22. Open question: none.

## Grounding

Tag: PARTIAL. Source: G3 REF-39.

- `DeadlineClockView` (`ClockContracts.cs:~345-356`) already has start ref and date, zone, template and version, kind, length, unit, due, days remaining, cap, pauses, extensions, corrections, `ChainParentClockId`, `SourceRunId`, `LateEntry`, status. Routes `GET /clocks/instances` and `/{id}` (clocks.view). Events started, paused, resumed, stopped, retargeted, breached carry the actor kind.
- Gaps (F5-REF-39-1): the view has no variant, no shutdown decision, no start transaction, no exceedance record id; `SourceRunId` gives the calculation, but the transaction is reachable only if the run stored its source (C-R2 item 2: the run stores the transaction id). F5-REF-39-2: the Angular clock panel exists for work order clocks; there is no appliance or exceedance clock page.
- Time zone and version are stored per clock at the start (REF-32, REF-35 in R3): the panel only displays them.

## Design

- Additive view fields: `variant`, `variantDecision` (who, when, why from the decision entry), `sourceTransactionId`, `exceedanceRecordId`, `lateDiscovered`, `provisional` with decision, `closedReasonKind`, `startRecordReviewSince`, `originalDueLocalDate` (public read of the original due), `dayCounting {startDayCounts, endInclusive, roll, status}` (unverified marker from the template), `contentVersionLabel` ("Template v1, in force on the start date").
- The exceedance detail returns the chain's clocks with these fields and the list of changes (corrections, variant, extensions, provisional decisions) with actor type and reason; each clock row links to the calculation run view (existing) and the transaction view (R1) so both open in two taps from the clock.
- Pause history shows both dates and `days_shifted`; extension history shows the old and new due and, for recorded rows, the submission date and the wording "no EPA notice recorded".
- Permissions: `clocks.view` for the generic routes, `refrigerant.view` for the exceedance panel, both at the appliance's site; no write on this screen.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Compliance lead lens: at audit she opens one clock and must see why the date is what it is, in one place, without asking the vendor [INF].
- Technician lens: tapping from a clock to the addition that caused it beats searching the log by date [INF].

## Acceptance

### REF-39-AC1: two taps to the transaction and the calculation (source acceptance)
- **Given** an exceedance at RK-1A created from a posting by Marcus Reyes, with its repair clock
- **When** Elena Marsh opens the clock from the exceedance detail and taps "Calculation" and, from the clock again, "Transaction"
- **Then** the calculation run view (inputs, parameter set, result `exceeds`, rate, threshold) opens in one tap and the transaction view (quantity, date, reason, who) in one tap, both showing the ids stored on the record

### REF-39-AC2: every required field is shown
- **Given** the repair clock with start 2027-03-01 (site zone Central), template version 1 in force on that date, length 30 days, no variant, due 2027-03-31, today 2027-03-20
- **When** the view is read
- **Then** it shows start event "refrigerant added, leak rate exceeded" with date 2027-03-01, zone Central, content version 1 with citation and effective date, length 30 days, variant none, due 2027-03-31, days left 11, empty pause and extension history, parent and child links, and a change list that is empty

### REF-39-AC3: every change with actor type and reason
- **Given** a clock that had a start correction (system, cause the transaction correction), a variant change (Elena, reason) and a pause and resume
- **When** the change list is read
- **Then** each change shows actor type (system or user), who, when (database clock), reason, old and new values, and the two dates of the pause; nothing is editable on the screen

### REF-39-AC4: the view for a clock with no variant or source
- **Given** a clock created by a person before the C-R2 transaction link existed (fixture) and one with a variant
- **When** both are read
- **Then** the first shows the calculation link and "transaction not stored" without an error, the second shows variant "industrial process shutdown" with the decision's reason and the 120-day length

### REF-39-AC5: permission (negative)
- **Given** a user holding `refrigerant.view` at Depot South only and a user with neither `clocks.view` nor `refrigerant.view`
- **When** each reads the exceedance at Harbor Cold Store and its clocks
- **Then** both get 404 for the record and the clock (same body as an absent id); negative control NC1: Elena at Harbor reads, 200; NC2: a user with `clocks.view` only reads the generic clock route, 200, without the exceedance panel

### REF-39-AC6: isolation and a moved appliance
- **Given** Alpha's clock at Harbor and an Eastern site, and Nadia Cole of organization Bravo
- **When** RK-1A is moved to the Eastern site after the start and Nadia calls the clock route
- **Then** the clock still shows zone Central and start 2027-03-01, Nadia gets 404, and the moved appliance's new clocks would store the new zone

## Deferred

Admin report of clocks whose zone differs from the site's current zone is R7 (REF-32 follow-up). Screen polish beyond the thin pattern is not built.
