---
id: REC-39
title: "Audit trail retention and review"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R3"
status: Resolved
source: "F3 file row REC-39; grounding G3 (REC-39); Addendum PD17"
tag: REUSE
decisions: ["PD17", "R9 of G3 (no retention stamp on audit rows)", "domain-rules 3, 11, 13"]
owner-overlap: "REC-36 (copies include related audit rows), REC-50 (R4, addenda only)"
screens: ["audit (Related to record filter)", "records/:id (History)"]
components: ["AuditQuery.RelatedToRecordId", "GET /audit?relatedToRecordId", "PackAuditVisibility join pattern", "structural scan Run9RoundR2Tests", "R2RetentionFloorTests audit_event refusal"]
---

# REC-39 - Audit trail retention and review

## Requirement

**Audit trail retention and review.** The audit rows of a Part 11 style record are kept at least as long as the record, and are available for review and copying (filter by record, user, signer, date). A purge of a record, if the customer ever sets one after retention ends (D10a), never removes audit rows earlier than the record. A legal hold reaches both. Acceptance (F3): the retention stamp of the audit rows equals or exceeds the record's; a purge dry run lists audit rows with their record. Priority: Must (Pack-1). Source: 21 CFR 11.10(e); WOM-49; D10, D10a.

## Grounding

Tag: REUSE with one filter nuance. Source: G3 REC-39, re-verified on main 6bc2978c.

- `audit_event` is `purge: false` and a purge policy for it is refused; the structural scan fails any source that deletes audit rows or drops partitions without the covered-until function (`Run9RoundR2Tests.cs:532-555`, `R2RetentionFloorTests.cs:214`, per grounding). Audit rows hold no retention stamp.
- Review: `AuditService.SearchAsync` filters by entity type, entity id, actor, action, site, text and business-day range with visibility rules applied (`Modules.Audit/AuditServices.cs:44-117`); "filter by record" is `EntityId == id` (:117), so the audit rows of the record's signatures, addenda and entries (their own entity ids) are not returned by a record-id filter.

## Design

- Add optional `RelatedToRecordId` to `AuditQuery` (route parameter `relatedToRecordId`): expands set-based to the record id plus the ids of its signatures, addenda, entries and links, with the existing hidden-type and hidden-field visibility.
- Do not add a retention stamp or an audit purge dry run (PD17): the acceptance is satisfied by construction (nothing purgeable) and pinned by the scan and the refusal test, both re-run, plus a planted-DROP control. Any future audit purge needs its own ruling from Scott.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Records lens (Walter Fontaine persona): an inspector asks for everything that happened to one record, including who signed it; the filter must follow the record, not only its own id [SME]. The stamp wording of the source is satisfied by never purging, not by a stamp.

## Acceptance

### REC-39-AC1: the related-to-record filter returns the record's signature events
- **Given** Alpha (synthetic) record "Cooler 2 sanitation check" with one entry, one signature by Imani Okoye and one addendum, and an unrelated record
- **When** Hana Ito with `audit.view` queries `relatedToRecordId` for the record
- **Then** the rows include `records.signature.signed`, the entry and addendum events and the record's own events, none of the unrelated record's rows; a plain `entityId` query still returns only the record's own rows

### REC-39-AC2: audit rows are never purged and the guard can fail (negative control)
- **Given** the structural scan, the purge-policy refusal test and a planted source file that drops an audit partition
- **When** they run
- **Then** the real tree passes, the planted file is reported, and creating a purge policy for `audit_event` is refused; no code path stamps audit rows

### REC-39-AC3: tenant isolation and hidden types
- **Given** Alpha's record id, Nadia Cole (administrator of organization Bravo) and Rosalie Vance for whom the record type is hidden by a visibility rule
- **When** Nadia queries `relatedToRecordId` with Alpha's id, and Rosalie queries the same
- **Then** Nadia gets zero rows (never a count, never another organization's row) and Rosalie gets zero rows for the hidden type; control: Hana gets the rows

### REC-39-AC4: the filter is read-only and repeat-safe
- **Given** the query run 20 times in parallel with a signing in progress on the same record
- **When** the runs finish
- **Then** every run returns a consistent snapshot (the signing row appears in later runs only), nothing is written, and the audit chain still verifies

## Resolution (Run 15 R3)
Resolved in the Run 15 R3 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R3 STOP IDLE); evidence: tests REC39_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
