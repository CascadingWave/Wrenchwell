---
id: WOM-52
title: "Core building blocks used by optional packs (tracking row)"
module: "Work Orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "Tracking row: every constituent entry is Resolved at R7 close (out of service, sealed records and addenda, retention registration; permits, inspection records and signatures); AC2 pack words checked by run3-r7b E2E; resolved, not yet live-verified by the orchestrator"
source: "Business_Requirements/cmms-business-requirements.md line 129; grounding_B1 WOM-52 and section 3 item 15; Architecture Addendum Run 3 D8"
parent: "WOM-26, WOM-27, WOM-47, WOM-48, WOM-49, WOM-11"
decisions: ["D7", "D9", "D11", "D8"]
owner-overlap: "Each constituent row owns its build; Modules F and K own pack content"
screens: []
components: []
---

# WOM-52 - Core building blocks used by optional packs (tracking row)

## Requirement

The umbrella row "core building blocks used by optional packs: permits, inspection records, certifications, out-of-service, document register" is not testable as one row (grounding_B1 section 3 item 15). It is a tracking row: no build work is assigned to it directly, and it is closed when its constituent blocks exist and are accepted. Industry content (lockout/tagout, food, fleet, HVAC, healthcare, regulated records) stays in optional packs, off by default.

Constituents and where each is built (NET-NEW unless stated):

| Block | Row or entry | Status needed to close this row |
|---|---|---|
| Safety panel and start gate | WOM-26, WOM-27 (minimal panel and permit check as Must, Addendum D8) | entry Closed |
| Inspection record | WOM-48 (stored result of an inspection checklist, D7) | entry Closed |
| Out-of-service and downtime merge | WOM-47, WOM-19 (REUSE `asset_status_event`, D14) | entry Closed |
| Retention and legal hold per record type | WOM-49, PEN-13 (D17, D18) | entry Closed |
| Qualification warning | WOM-11 (REUSE qualification records, PLT-18, Run 2 C-03) | entry Closed |
| Permit block and certification block | WOM-27 permit check; certification via qualification records (REUSE) | covered by the WOM-27 and WOM-11 entries; a full permit engine is a pack item (CG-28), recorded as such |
| Document register | REUSE Run 1 documents (`frontend/src/app/features/asset-records/documents.ts`) | no new build; link from steps only |

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: core blocks exist without industry content; counsel decides applicability [V grounding_B1 WOM-52].
- Priya Nair [SME]: switching a pack off must not delete its records [V grounding_B1 WOM-52].
- Pack switching itself (record types registered as data) is Module F/K; Run 3 only keeps the registry shape open (PEN-13 catalog) [INF].

## Acceptance

### WOM-52-AC1: Row closes only when constituents are closed

- **Given** the constituent entries listed above
- **When** the Orchestrator reviews this tracking row
- **Then** it is closed only if every listed entry has status Closed, and each closure line names the entry

### WOM-52-AC2: Pack off shows no pack content

- **Given** no pack is enabled for an organization
- **When** a user opens work order screens and settings
- **Then** only core blocks appear and no lockout/tagout, food, fleet or HVAC content is visible

### WOM-52-AC3: Record types registered as data

- **Given** work orders and requests are registered in the retention record-type catalog (PEN-13)
- **When** the catalog is read
- **Then** both are listed with a regulated flag, with organization scoping, and a user of organization B sees none of A's settings (404/empty)

### WOM-52-AC4: Switching a pack off keeps records (guard)

- **Given** a fixture pack record type with stored rows
- **When** the pack is switched off
- **Then** the rows remain, are not deleted, and are read-only until it is switched on

## Out of scope here

Pack content (Modules F, K), a permit engine beyond the WOM-27 check (CG-28), pack toggle UI (Module F). No Developer task is created for this row.

## Open questions

- AC4 needs a pack switch to exist; if none exists in Run 3, the guard is a design check recorded at closure, not a test.

## Test notes

Review-only: closure is a checklist over entries. AC2 and AC3 are checked by e2e/api on the screens built by the constituents.

## Run 9 amendment (AM-07)

AM-07 (Run 9 round R5, Addendum D25, 2026-11-14): the first sentence now reads "Core building blocks used by optional packs: permits (PEN-34), certifications (PEN-28), document register (PEN-35, 36), record types (PEN-13), holds (PEN-37), inspection records (WOM-48)." Out of service stays reachable through the parent row WOM-47. The second sentence about optional packs is unchanged; this entry stays Closed. Recorded in docs/requirements/run9-amendment-log.md.
