---
id: WOM-50
title: "Regulatory inspection tracker"
module: "Work orders (WOM)"
priority: Must
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/grounding_B2.md section 2 row WOM-50; grounding_B1.md PMS-22; grounding_A.md sections 4 and 5; Addendum v1 D11, D13, D21, D25"
parent: "WOM-50 (Module A). HCF-01 is a pack hook; Module F not drafted. Round R5."
decisions: ["Addendum D6", "Addendum D13", "Addendum D21", "Addendum D25", "D10", "D11", "D12"]
owner-overlap: "PMS-22 (reminder service), PMS-01/03/13 (protected attributes), PMS-23/24, PMS-14 (retire decision), WOM-47 (out of service), files service"
screens: ["scr-ins-tracker-list", "scr-ins-tracker-detail"]
components: []
---

# WOM-50 - Regulatory inspection tracker

## Requirement

Full source text: "Regulatory inspection tracker in the core: requirement, authority, frequency, due date, performed date, inspector, result, certificate document, expiry, next due. Items generate work orders through the preventive maintenance engine. HCF-01 is a pack hook; Module F is not yet drafted."

Screens: scr-ins-tracker-list (status chips icon plus word, due 30/60/90 counts), scr-ins-tracker-detail (certificate, expiry, documents, reminders, result). Permission area: scheduling (scheduling.view to read; record results with scheduling.edit; define with scheduling.create and protected edits through scheduling.approve).

REUSE: the PM engine of PMS-01..12 (PM schedules flagged `regulatory`), the files service for certificate documents, the reminder service of PMS-22, work order creation routine for the failure follow-up. NET-NEW: `inspection_instance` (M049) with authority, citation, certificate number and expiry, inspector, result, document references, reminder thresholds.

State table (inspection instance). Due > Scheduled (an order exists and is scheduled) > Performed (result recorded) > Passed | Failed; Passed > Sealed. Failed creates a follow-up order through the creation routine (PMS-16 levels) and may hand off to out of service (WOM-47) with sign-off; a Failed instance is re-performed as a new instance. Roles: scheduling.edit records Performed; a different person with scheduling.approve seals a regulated Passed. Guards: protected attributes (authority, citation, hard max) change only by proposal (D6); expiry and next due are derived once; a certificate expiry earlier than next due is shown as the controlling date. Timers: reminder thresholds through PMS-22; overdue past hard max escalates and the item can never be cancelled.

Decision (D21, D25): Sealed records are content-frozen, corrections by dated addendum, regulated, retained and never purged (RS). Audit: `scheduling.inspection.due`, `.scheduled`, `.performed`, `.passed`, `.failed`, `.sealed`, `.reminded`, `.expired`. The tracker is a record-keeping aid, not certification of any authority's requirement; no regulatory number is hard-coded (rule data with citation).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: can it be produced, who did what when, could it be quietly changed; sealed on pass [V].
- Terrence Boudreaux [SME]: contractor inspectors have a company and qualification reference rather than a user [INF].
- Raymond Guidry [SME]: the short list is what is expiring in 30, 60, 90 days [INF].
- Late certificate upload, one requirement over 40 assets (40 instances) and building-level items without an asset are real edges [V grounding_B2].
- Early completion resetting the clock is a practitioner call, default no extension [U].

## Acceptance

### WOM-50-AC1: Generation and reminder

- **Given** an annual requirement with hard max 12 months and lead 60 days
- **When** the sweep reaches 60 days before the limit
- **Then** an order is generated through the PM engine, an instance is Due, a reminder is sent once, and the tracker shows the maximum with its citation

### WOM-50-AC2: Pass seals and derives next due

- **Given** a performed inspection with certificate document and expiry in 12 months
- **When** a user with scheduling.edit records Pass and a different person with scheduling.approve seals
- **Then** next due is computed, `scheduling.inspection.sealed` is audited, and later changes are only by addendum with the original visible

### WOM-50-AC3: Fail follows up

- **Given** a performed inspection
- **When** Fail is recorded
- **Then** one follow-up order is created, `scheduling.inspection.failed` is audited, and an out-of-service hand-off needs sign-off

### WOM-50-AC4: Overdue is never cancelled (negative)

- **Given** an instance past its hard maximum
- **When** any user or automation rule tries to cancel it
- **Then** the cancel is refused, it escalates, and it stays on the tracker as overdue

### WOM-50-AC5: Dedicated edges

- **Given** a certificate expiring before next due, a contractor inspector, and a requirement over 40 assets
- **When** results are recorded and the tracker is listed
- **Then** the earlier expiry controls, the contractor is stored as company plus reference, 40 instances exist, and the user without scheduling.edit sees controls disabled with the reason

### WOM-50-AC6: Retention and isolation

- **Given** sealed instances in organizations A and B and a Site A-only user
- **When** a purge run executes and the user requests a Site B instance
- **Then** sealed records are not purged, the out-of-site id answers 404, and B rows are never listed

## Out of scope here

Pack content (HCF-01); derived valid-through date (CG-34 later); certification of any requirement.

## Open questions

- Early-completion reset (practitioner; default does not extend).

## Test notes

backend: state transitions, seal freeze trigger, retention flag. api: 404. integration: purge refuses sealed rows.

## Resolution (Run 4)

- Evidence: Run 4 round R5 (R5a backend, R5b frontend, R5c two-person seal and pre-use corrections; the R5 commit) on branch feature/20261104-wrenchwell-run4. Regulatory inspection tracker: inspection_instance per generated cycle and asset (M051) with the state table Due, Scheduled, Performed, Passed, Failed, Sealed; result form (no default; contractor stored as company plus qualification reference; certificate required when the requirement says so; certificate file through the existing file service); Pass leaves the item Passed and a DIFFERENT person with scheduling.approve seals it (fork K97, the AC2 reading; RS): content freeze trigger, PM advanced, valid-through derived as the earlier of certificate expiry and performed plus hard maximum, next due derived, 'expires before next due' flag; Fail creates one follow-up through the creation routine and a retest item; overdue never cancelled (no route, a cancelled order leaves the item Due and overdue); addenda only after seal (corrections by another person); add existing certificate; export audited; expiry flag; reminders through the one service; retention regulated and never purged; scr-ins-tracker-list and scr-ins-tracker-detail. Scale: generation tested over 3 assets per requirement (the same per-instance path as the 200-asset PM generation test). Tests: InspectionTrackerTests, R5IsolationTests, Run4RoundR5Tests; vitest ins-r5b; E2E run4-r5.
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).

## Gate 4 hardening (Run 4)

- Evidence: Gate 4 commits 43bcc15 (Compliance/Security fixes, M057) and 5d72177 (self-close review fixes) on branch feature/20261104-wrenchwell-run4. G4-A4 (K160): an entered certificate is stored Passed and sealed by a DIFFERENT person with scheduling.approve. G4-C9: an inspection schedule past the hard maximum is refused unless the PM's hard-max action is warn, which needs a reason. Disclosed edits: InspectionTrackerTests entered certificate, e2e run4-r5 seal step. Tests: Gate4Stream1Tests G4A4_*, Gate4Stream3Tests.
- Disposition: resolved, verified by automated tests (red-first plus sibling, full regression at the Gate 4 head); not yet live-verified in an orchestrator walk (Gate 5).

## Review fix round 1 (Run 4)

- Evidence: Review fix round 1 commits fa29172 and 49833e5 on branch feature/20261104-wrenchwell-run4. F10 (S3): the inspection CSV export keeps only rows at the caller's scheduling.export sites; the tracker list is unchanged. Tests: ReviewFix1SitesTests F10_*.
- Disposition: resolved, verified by automated tests (red-first plus sibling, full regression at the round head); not yet live-verified in an orchestrator walk (Gate 5).
