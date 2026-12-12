---
id: WRQ-05
title: "Duplicate view before submit (WITHDRAWN, merged into WRQ-15)"
module: "Work requests (WRQ)"
priority: Withdrawn
phase: run3
slice: S2
status: Withdrawn
resolution: "Withdrawn in the requirement; merged into WRQ-15 (rule-based duplicate suggestions, R3). Entry only, nothing built."
source: "Runs/Run3/work/s2_rows.md row WRQ-05; docs/requirements/modules/cmms-business-requirements.md line 31; PR03 2.2"
parent: "WRQ-05 (Module A). WITHDRAWN, merged into WRQ-15; WRQ-15 is the single owner."
decisions: ["PR03 2.2"]
owner-overlap: "WRQ-15 owns the behaviour, including privacy limits for anonymous users; WRQ-07 owns linking"
screens: []
components: []
---

# WRQ-05 - Duplicate view before submit (WITHDRAWN, merged into WRQ-15)

## Requirement

Full source text: "**WITHDRAWN, merged into WRQ-15 (PR03 2.2).** Original text kept for history: Before submit, the requester sees open requests and work orders for the same asset or location and can add information to one instead of creating a duplicate. WRQ-15 is the single owner of this behavior, including the privacy limits for anonymous users."

Status: WITHDRAWN. This entry exists only so the withdrawn id stays traceable for an auditor. Nothing is built for WRQ-05; the behaviour is built and tested once under WRQ-15 (Should, 1a-S, round R3). No screen, no table, no permission area, no audit event. NET-NEW and REUSE: not applicable.

Decision: do not implement twice; any test or screen that would cite WRQ-05 cites WRQ-15 instead.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: one owner for the duplicate behaviour avoids two rules drifting apart [INF].
- Walter Fontaine [SME]: an auditor tracing a withdrawn id must find where it went; this entry and the WRQ-15 reference are that trace [V grounding_B2].
- Priya Nair [SME]: the anonymous privacy limits live in WRQ-15 (count only, capped) [V].

## Acceptance

### WRQ-05-AC1: Withdrawn and traceable

- **Given** the requirements set
- **When** the traceability report is generated
- **Then** WRQ-05 appears as Withdrawn with the pointer "merged into WRQ-15" and no build task

### WRQ-05-AC2: No second implementation (negative)

- **Given** the build and test code of Run 3
- **When** a reviewer searches for the WRQ-05 id in tests or screens
- **Then** none carries it as an owner; duplicate-suggestion behaviour is tested only under WRQ-15

### WRQ-05-AC3: Behaviour is covered by the owner

- **Given** an asset with open requests
- **When** a requester picks that asset
- **Then** the duplicate panel behaviour is that specified in WRQ-15, including the anonymous count-only rule, and the phone (320 px) collapsed-panel placement defined there

## Out of scope here

Everything functional: see WRQ-15.

## Open questions

- None.

## Test notes

traceability check only; no new test.
