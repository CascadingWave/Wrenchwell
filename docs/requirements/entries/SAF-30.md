---
id: SAF-30
title: "Tagout-only procedures"
module: "Pack A Safety (SAF, Module F1)"
priority: Should
phase: run12
slice: "F1"
round: "R3"
status: Resolved
source: "Business_Requirements\\cmms-business-requirements-F1-safety-pack.md row SAF-30 (Should, Pack-2); core G15, G16"
tag: PARTIAL
decisions: ["Addendum S5", "Addendum S6", "Addendum S13", "Addendum S29", "Addendum S30"]
owner-overlap: "SAF-17 isolation points (R1), SAF-29 roster, SAF-28 record, PEN-27, PEN-39"
screens: []
components: []
---

# SAF-30 - Tagout-only procedures

## Requirement

Full source text of the row: "**Tagout-only procedures.** For a procedure that uses tagout, the review also covers each **affected** employee, and the record has a section for the tag-limitation topics the source lists. The pack shows a prompt when a procedure's isolation points include any that can be locked out but are tagged (a "full employee protection" demonstration reference must be attached; the system only checks that a document is attached)."

Priority cell: Should (Pack-2). Source cell: REG [V] 1910.147(c)(6)(i)(D), (c)(7)(ii)(A) to (F), (c)(2)(ii), (c)(3); OSHA directive paragraph 5.a(2). Open question cell: Counsel or safety person: what counts as demonstrating "full employee protection".

Scope note: this row is Should and Pack-2 and is built in this run only as the tagout-only part of the periodic inspection (ruling S12/S13 keeps Pack-2 parts in the same run; S29 does not defer it). It does not touch the per-job lockout record.

## Grounding

Tag: PARTIAL. REUSE: the group roster covers affected employees (PEN-27); the extra topic fields are record-type fields. NET-NEW: the isolation-point prompt and the "document attached" check.

Evidence (G4):
- Group slot as SAF-29 (`signature_slot_rule.signer_mode='group'`, `RecordSigning.cs:~395-402`); topic fields as pack data `choice`, `bool`, `text` (`PackRecordSupport.cs:221-243`).
- No attachment on pack records (not found by `attachment|FileObject|file_id` in `PackRecord*.cs`); `document_link` targets only asset, location_node, asset_class (`MIG/M099:259`).
- Isolation points per procedure belong to SAF-17 (R1); G15 and G16 are closed (PEN-27, PEN-39).

SAF findings carried for this row (G4):
- F1 "attached document" has no storage on pack_record. Ruling S5a resolves it without a file table: field kind `document_ref` points at a core `document` (M099, revisions), so "a document is attached" means "a document reference is set".
- The prompt depends on SAF-17 isolation-point data (R1 stores them as entries on the procedure header, S6).

## Design

- Tagout detection: the procedure header (S6) has isolation-point entries with `can_lock_out` (yes or no) and `method` (lock or tag), defined by R1 (SAF-17). At creation of a `lockout_inspection` the service sets two hidden fields from the header: `uses_tagout` (any entry with method tag) and `full_protection_prompt` (any entry with `can_lock_out` yes and method tag). Both are re-read at certify so a header change before certification is reflected.
- Affected employees: when `uses_tagout` is true the roster of slot 1 also seeds persons holding the scoped qualification role `affected` for the procedure (S14), as `record_slot_assignment` rows. Same acknowledgment mechanism, each by name (SAF-29).
- Tag-limitation topics: six `choice` fields `tag_topic_a` to `tag_topic_f` (values `covered`, `not_covered`, `not_applicable`), labelled by citation only ("(c)(7)(ii)(A)" to "(F)", starter, review by your safety person; no standards text is shipped, S1), shown only when `uses_tagout` is true, required at certify then (`required_if`, S5e).
- Prompt and attachment: when `full_protection_prompt` is true the detail form shows the prompt "Some isolation points can be locked but are tagged. Attach the document that shows full employee protection." and field `full_protection_doc` (document_ref) is required at certify (`required_if full_protection_prompt = true`). The system checks only that a document reference exists and is visible to the user; it never judges the content.
- Endpoints: no new route; fields set through `PATCH /pack-records/{id}` (`pack_records.edit`); a document reference to a document the user cannot see is refused with the same 404 as an unknown id.
- Audit: existing record events (`records.packrecord.updated`); certify refusal is not audited (validation); no new event.
- Retention: follows `lockout_inspection` (keep). RS: audit, isolation (document reference). Refusals (S27): none specific.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: what counts as "full employee protection" is for counsel; the product should only make sure a reference is attached and say plainly that it did not judge it.
- Rosalie Thibodeaux [SME]: tagout-only machines are common on small lines; the extra section must appear only when the procedure needs it, or every inspection grows six extra fields.

## Acceptance

### SAF-30-AC1: affected employees and topics appear for a tagout procedure
- **Given** procedure ECP-040 whose header has two isolation points, one `can_lock_out` yes with method `tag`, and qualifications `authorized` for Alice Reyes and `affected` for Jon Pike and Kim Aziz
- **When** the inspection record is created on 2027-02-17
- **Then** `uses_tagout` and `full_protection_prompt` are true, the slot 1 roster holds Alice, Jon and Kim, the six topic fields and the prompt are shown, and for ECP-014 (all locks) none of them are shown

### SAF-30-AC2: certify refused until a document is referenced (negative)
- **Given** the record of AC1 with topics a to f answered and `full_protection_doc` empty
- **When** the inspector signs slot 2
- **Then** the sign is refused 422 `certify_incomplete`, "Cannot certify: Full employee protection document is empty."; after Bao sets `full_protection_doc` to document DOC-0881 the sign succeeds; a reference to a document of another organization answers 404 and stores nothing

### SAF-30-AC3: topics required only when tagout
- **Given** the ECP-014 record (no tagout) with the topic fields hidden and empty
- **When** the inspector signs slot 2 with all SAF-28 fields complete
- **Then** the sign succeeds; the topic fields are not part of the signed content

### SAF-30-AC4: isolation with a negative control
- **Given** the record of AC1, an administrator of organization Bravo, and an Alpha user without Plant 1 access
- **When** each sets `full_protection_doc` through `PATCH /pack-records/{id}`
- **Then** both get 404 with the same body as an unknown id and the record is unchanged; control NC1 an Alpha Plant 1 `pack_records.edit` holder gets 200

### SAF-30-AC5: audit atomic and header change before certify
- **Given** the record of AC1 and a header change on 2027-02-18 that sets the tag point to a lock (method lock) before certification, plus a forced audit failure case
- **When** the inspector signs slot 2 on 2027-02-19, and in the failing case the audit writer fails
- **Then** `full_protection_prompt` is re-read as false and the sign succeeds without a document; in the failing case no signature row exists

## Deferred

The prompt data depends on the isolation-point entries of SAF-17 built in R1; if R1 stores the method differently the field names above follow R1's layout. Owner: R1 for the header layout. What counts as full protection is a counsel question (S30).

## Resolution (Run 12 R3)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters 6af8abc2 and 6ddf89b7 before R3; schema f5bfa931 (M122) and M123 in e43952f7; red tests by the QA Engineer subagent before the code 07bd87d3 and 6e4ad124; code e43952f7 (inspection engine), 082b0023 (marker guard, KPI version as a person-approved draft F743, release notes), daeea342 (screens); E2E run12-r3.
- Suites: unit 2481; integration Run12.R3* 69/69, whole INT/Run12 464/465 at the R3 checkpoint then SAF33_AC2 green after F740, Run9/Run6 regression 557/557, KPI/reporting 744/744 and 83/83 on the final calculator; structural sweep of every class scanning the touched files green; frontend 2192/2192; E2E run12-r3 3/3 + slowmo, run12-r1, run12-r2, run3-r4b, route-sweep-r6 green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
