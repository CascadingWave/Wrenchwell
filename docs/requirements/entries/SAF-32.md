---
id: SAF-32
title: "Certification record"
module: "Pack A Safety (SAF, Module F1)"
priority: Must
phase: run12
slice: "F1"
round: "R3"
status: Resolved
source: "Business_Requirements\\cmms-business-requirements-F1-safety-pack.md row SAF-32 (Must, Pack-1); core WOM-30, WOM-51, PD20, PLT-24, PLT-58"
tag: PARTIAL
decisions: ["Addendum S5", "Addendum S11", "Addendum S13", "Addendum S23", "Addendum S24", "Addendum S27", "SFD6"]
owner-overlap: "PEN-13 pack record registry, PEN-14 signature level, PEN-15 retention floor, PEN-19, PEN-24, PEN-28 certification, SAF-27, SAF-28, SAF-68 (R6), SAF-69 packet (R6), SAF-71"
screens: ["Pack record detail", "Certificate print page"]
components: []
---

# SAF-32 - Certification record

## Requirement

Full source text of the row: "**Certification record.** Certifying the inspection creates a certification record with: machine or equipment, date of inspection, employees included, person who performed it. It is a **regulated record**: signed (simple signature by default; Part 11 style if the customer enables it, WOM-51), locked on signing, then addenda only (WOM-30, PD20). Rules, imports and AI cannot create or sign it (PLT-58, SAF-71). It can be printed and exported with its audit trail (PLT-24, PLT-31). Retention is a setting with a default (SAF-68). **Acceptance:** Given a certified record, when anyone attempts to edit a field, then the edit is refused and a dated addendum can be added with a reason."

Priority cell: Must (Pack-1). Source cell: REG [V] 1910.147(c)(6)(ii); OSHA directive paragraph 5.c; CORE WOM-30, WOM-51, PLT-24; SME:WF. Open question cell: Whether an electronic signature satisfies "certify" is a counsel question.

## Grounding

Tag: PARTIAL. REUSE: the registry (regulated, addenda only, closing statuses), `record_signature` with simple or Part 11 level, human-only guard, versioned retention default, export and hold. NET-NEW: lock on signing, the certificate print layout, the audit-reference correction.

Evidence (G4):
- Regulated type and addenda: closed regulated record never changes (`ck_pack_record_closed`, `sealed_regulated`); `AddAddendumAsync` (`PackRecordService.cs:~291`); `pack_record_addendum` regulated type (`system-seed.json:308`).
- Signature is immutable, human only, hash and content stored (`MIG/M089`, insert at `PackRecordService.cs:~246-258`); level per type effective-dated (`LevelNowAsync` `:~268`); strict Part 11 default needs password plus second factor (`:~240-245`).
- Lock on sign is not built: `SignVisibleAsync` (`PackRecordService.cs:~225-262`) only inserts the signature; the freeze comes from a closing status (`:126,149`); a signed record that is not closed stays editable (verify reports `changed_after_signing`).
- `app.certification` (`MIG/M095:286-304`) has `reason` NOT NULL even for `certified`, and fixed generic columns; its service `CertificationService`, event `records.certification.recorded`.
- Person-only: `access.EnsurePerson()` (`PackRecordService.cs:91,124`), `HumanSigner.Ensure` (`SignatureContracts.cs:52`), DB CHECK on actor kind (M089).

SAF findings carried for this row (G4):
- F1 "locked on signing" is not true today (above); ruling S5f builds it.
- "Machine, date, employees, person" are not columns of `app.certification` and `reason` is required there. Ruling S13: certification is the `record_signature` on the pack record (not an `app.certification` row); the certificate facts are the inspection record's fields.
- A certificate print layout is not found; export and packet exist.
- F1 cites PLT-31 for audit export; the right rows are PLT-24 and PLT-41 (addendum section 1, S24). The entry uses PLT-24 and PLT-41.

## Design

- Slot 2 `certify` of `lockout_inspection`: single signer, meaning `certified`, level from PEN-14 (simple default; Part 11 where the organization enabled it, strict ceremony through `ISigningCeremony`). Requirements at the slot: required-at-certify (SAF-28), qualification `authorized` (SAF-27), separation rule (SAF-27), no override.
- Lock on signing (S5f, built in R1 as a generic mechanism, used here): in the same transaction as the slot 2 signature the service sets `pack_record.locked_at`, `locked_by_signature_id`, status `certified` (closing), `closed_at`, `sealed_regulated` true, stamps retention (anchor `pack_record.closed`), and completes the open review task (SAF-25 successor created). Fields can no longer change; mutable data lives in child entries (deviations, roster acknowledgments). Edit attempts answer 409 `record_locked`, "This record is signed and locked. Add an addendum with a reason instead of editing it." An addendum (`POST /pack-records/{id}/addenda`, `pack_records.edit`, reason 3 to 1000 characters) stores a dated `pack_record_addendum`; `GET /pack-records/{id}/effective` overlays it. Regulated records cannot be reopened.
- Certificate content: machine or equipment (linked assets), date of inspection, employees included (acknowledged at signing, plus pending count), the person who performed it, procedure and revision, method, result, open deviations at certification, signer name printed, meaning, level, hash and algorithm (`sha256-jcs`), layout version. Print page `GET /pack-records/{id}/certificate` (`pack_records.view`) renders it with a QR to the record; the print is audited. Export with the audit trail through the existing single-record export (PLT-24) and the pack record packet kind (S24, built in R6; PLT-41).
- Wording: the page and certificate say "records" and "certified by <name> on <date>" as an entry in the register; no wording claims regulatory compliance (S4 and the Gate 1 check).
- Person-only (S27): a rule, import, AI actor or service account cannot create, sign or lock this record; refusal is named and audited with actor_kind in `records.signature.refused`; a test attempts a rule that signs a certification (SAF-71 test, shared with R6).
- Retention (S23): record type `lockout_inspection` default keep, floor "none stated" (SFD6, F1 open question 5 for counsel); an administrator may set a period; shorter than a future floor needs reason and a person holding `retention.acknowledge_floor`; legal hold overrides.
- Audit (same transaction): `records.packsignature.signed`, `records.slot.completed`, `records.packrecord.locked` (generic, R1), `records.packrecord.closed`, `records.inspection.certified`, `records.packaddendum.added`, `records.inspection.certificate_printed`, `records.inspectionclock.renewed`.
- Tables: none new. RS: signatures, audit, retention, export, AI refusal.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: his Gate 5 test is the certificate for one machine handed to an auditor in under a minute with proof it was not altered; the lock plus the hash plus the addendum overlay are what that needs.
- Imani Broussard [SME]: "AI never signs" must be provable: the actor kind is on the refusal row, and the table CHECK rejects a non-human signer.

## Acceptance

### SAF-32-AC1: certify and lock (source acceptance)
- **Given** the complete record for ECP-014 (inspection 2027-02-10, assets Press 4 and Press 5, performed by Bao Tran), simple signature level, and Alice and Greg acknowledged
- **When** Bao signs slot 2 on 2027-02-10 at 15:42 America/Chicago
- **Then** one `record_signature` at record_version 4 has a 32-byte hash and `hash_alg` `sha256-jcs`, the record is `certified` with `locked_at` set and `closed_at` 2027-02-10, and `records.inspection.certified`, `records.packrecord.locked` and `records.packrecord.closed` are in the audit; the successor review task is due 2028-02-10

### SAF-32-AC2: edit refused, addendum accepted (source acceptance, negative)
- **Given** the certified record of AC1
- **When** a user sends `PATCH /pack-records/{id}` with result "not_satisfactory", then `POST /pack-records/{id}/reopen`, then an addendum of kind `note` with reason "Press 5 removed from service 2027-06-01"
- **Then** the edit is 409 `record_locked` with the text above, the reopen is 409 `record_sealed_regulated` ("A regulated record cannot be reopened."), no audit row is written for either refusal, the addendum is stored with date and reason, and `GET /pack-records/{id}/effective` shows the original plus the addendum

### SAF-32-AC3: person-only and strict ceremony (negative)
- **Given** the open record, a rule whose action tries to sign, an AI service account, and an organization with Part 11 level enabled
- **When** the rule and the service account call the sign endpoint, and a human signs with only a password
- **Then** the first two are refused 403 with `actor_kind` rule and `ai`, audited, and the table CHECK would reject a non-human signer; the password-only signature is refused until the second factor is given; no `record_signature` exists after the refusals

### SAF-32-AC4: print and export with audit trail
- **Given** the certified record and an administrator with `pack_records.view`
- **When** the administrator opens the certificate page on 2027-02-12 and runs the single-record export
- **Then** the certificate shows the equipment, 2027-02-10, employees included, performer, hash and the open-deviation count, `records.inspection.certificate_printed` is written, and the export holds the record, addenda, signature and audit trail

### SAF-32-AC5: isolation with a negative control
- **Given** the certified record in Alpha, an administrator of organization Bravo, and an Alpha user without Plant 1 access
- **When** each calls `GET /pack-records/{id}/certificate` and `POST /pack-records/{id}/addenda`
- **Then** both get 404 with the same body as an unknown id and see no field or hash; control NC1 an Alpha Plant 1 `pack_records.view` user gets 200 on the certificate

### SAF-32-AC6: audit atomic, idempotent, concurrent signature
- **Given** the sign request sent twice with `X-Client-Operation-Id` 0192f0aa-3200-7000-8000-000000000001, a second inspector signing the same slot at the same second, and a forced audit failure
- **When** the requests run
- **Then** one signature and one lock; the second inspector gets 409 `slot_already_completed`; in the failing case there is no signature and the record is not locked

## Deferred

The audit packet kind for pack records (SAF-69) and the retention floor editing screens (SAF-68) are built in R6; this entry relies on the existing single-record export until then. Owner: R6.

## Resolution (Run 12 R3)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters 6af8abc2 and 6ddf89b7 before R3; schema f5bfa931 (M122) and M123 in e43952f7; red tests by the QA Engineer subagent before the code 07bd87d3 and 6e4ad124; code e43952f7 (inspection engine), 082b0023 (marker guard, KPI version as a person-approved draft F743, release notes), daeea342 (screens); E2E run12-r3.
- Suites: unit 2481; integration Run12.R3* 69/69, whole INT/Run12 464/465 at the R3 checkpoint then SAF33_AC2 green after F740, Run9/Run6 regression 557/557, KPI/reporting 744/744 and 83/83 on the final calculator; structural sweep of every class scanning the touched files green; frontend 2192/2192; E2E run12-r3 3/3 + slowmo, run12-r1, run12-r2, run3-r4b, route-sweep-r6 green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The certification is the slot 2 record_signature; the record locks on signing (status locked, label Certified, F501). Owed counsel question: whether an electronic signature satisfies the certification (S30). The orchestrator closes after merge.
