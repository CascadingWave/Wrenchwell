---
id: FLT-37
title: "Certification signature by the recorded inspector only, closing the report as a regulated record"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R3"
status: Resolved
source: "F4 file row FLT-37 (F4-E); grounding G3 (FLT-37, headline 7)"
tag: REUSE
decisions: ["Run 13 Addendum FL15", "Run 13 Addendum FL23", "Run 12 Addendum S27", "Run 12 Addendum S5f", "FLT-54", "FLT-55"]
owner-overlap: "WOM-51, WOM-30, WOM-25 (certification building blocks, not used: pack record signature), FLT-36 (the report), FLT-35 (PM completion), FLT-44 to FLT-46 (qualification check, R4), FLT-54 and FLT-55 (AI and rules limits, verified in R5), FLT-57 (permissions, R1)"
screens: ["Pack record detail (existing, Sign action)"]
components: []
---

# FLT-37 - Certification signature by the inspector

## Requirement

**Certification signature by the inspector.** Only the person recorded as the inspector can sign the certification (WOM-25, WOM-51; simple level unless the customer chooses Part 11 style). No rule, import or AI can sign or fill the certification text (FLT-54, FLT-55). Signing closes the report as a regulated record (addenda only). Extension point: WOM-51, WOM-30, WOM-25.

Priority (F4 file): Must (Pack-1)

Source (F4 file): REG [V] 396.21(a)(1), (a)(6); CORE WOM-51, WOM-30, PLT-58

Open question (F4 file): none

## Grounding

Tag: REUSE. Fleet adds no signing code; the one new behaviour (the signature completes the PM) is specified in FLT-35.

- Layout key `slot_signers` maps a slot to a `user_ref` field so only that person signs (`Packs.Contracts/PackManifestValidation.cs:285-299`); `lock_on_signing` (`:283`); `PackRecordService.LockAsync`, columns `locked_at`, `locked_by_signature_id` (M114:18-19); refusals 409 `record_locked` and `record_sealed_regulated` (`PackRecordR12Contracts.cs:21`, `PackRecordContracts.cs:52`); addenda in `pack_record_addendum`.
- Simple level per record type (`signature_level: "simple"`, `safety_equipment.pack.json:432`, M091).
- Person-only (S27): `RegulatedActorGate` refuses rule, import, AI, sync and system actors for any regulated type with a layout (`Retention/PackRecordR12Support.cs:216-253`), writing one `records.regulatedaction.refused` row each; DB backstop PEN-24.
- The signature stores content, named hash and the printed name (`record_signature.signer_name_printed`, `record_hash`, `hash_alg`, `InspectionCertificationService.cs:~108`).
- Route: `POST /pack-records/{id}/sign` (`PackRecordService.SignAsync :373`).

F4- findings:
- F4-FLT-37a: F4 cites "WOM-51, WOM-30, PLT-58 (extension)"; the working route is the pack record sign path, not WOM-30. WOM-25 stays work-order bound and is not used here (Addendum FL8).
- F4-FLT-37b: F4 cites FLT-54 and FLT-55 for the AI and rule bar; it is the shared guard S27, already general (this entry's tests cover the periodic report; R5 verifies end to end).
- F4-FLT-37c: the core tracker seal by a different `scheduling.approve` person collides with the inspector signature (headline 7); the collision rule is decided in FLT-35 (pack path wins).

## Design

- Data only: layout `slot_signers {1: inspector_user}`, `lock_on_signing: true`, `signature_slot_rules` slot 1 meaning `certified`, `signature_level: simple` (a customer who chooses Part 11 style raises it through the existing PEN-14 setting). The person named in `inspector_user` is the only person who can sign; the signer must hold `pack_records.sign` (role template of R1, FLT-57); a person other than the named inspector cannot sign even with the verb.
- Qualification: the R4 qualification requirement (FLT-46) attaches to slot 1 as data; nothing here depends on it. The signing dialog shows the certification statement string from pack data (wording is counsel's; shipped with the `unverified` marker, no AI draft, FL1).
- On signing, in one transaction: signature stored with hash and layout version, record locked and closed, retention stamped, the PM completion of FLT-35 runs, and the report's failed-component work orders (FLT-39) are created before the lock.
- Endpoints (existing): `POST /pack-records/{id}/sign` (`pack_records.sign`; body `slot_no`, `meaning`, credentials per level; errors 403 actor, 409 `slot_already_completed`, 409 not the slot signer, 422 `certify_incomplete`), `POST /pack-records/{id}/addenda` (`pack_records.edit`).
- Audit (same transaction): new `records.periodic.certified` (record id, vehicle, inspector, inspection date, component pass and fail counts); reused `records.packsignature.signed`, `records.packrecord.locked`, `records.packrecord.closed`, `records.signature.refused`, `records.regulatedaction.refused`. Retention: via FLT-36 and FLT-22. RS (signatures, identity, audit): person-only signature, no sign-on-behalf, hash stored.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: 396.21(a)(6) uses the word "certifies"; whether a simple electronic signature meets it is a counsel question (F4 open question 4), recorded and not answered here.
- Terrence Boudreaux [SME]: the person who inspected signs; a manager signing for a technician is the shortcut the record must not allow.

## Acceptance

### FLT-37-AC1: only the recorded inspector signs (source acceptance)
- **Given** a complete report for TRK-101 naming Luis Ortega as `inspector_user`, and Dana Whitfield who holds `pack_records.sign`
- **When** Dana attempts to sign, then Luis signs on 2027-03-02
- **Then** Dana is refused 409 (not the slot signer) and `records.signature.refused` is written; Luis's signature succeeds, the report is certified, locked and closed, and the printed name and hash are stored

### FLT-37-AC2: no rule, import, AI or sync actor can sign or fill the certification (negative)
- **Given** an AI service account, a rule action and an import row that each target the report's sign or `certification_statement_ack`
- **When** each attempts the call
- **Then** each is refused 403 with its actor kind named, one `records.regulatedaction.refused` row is written per attempt, and the record is unchanged

### FLT-37-AC3: signing closes the record; fixes are addenda
- **Given** the signed report
- **When** a user edits a component result and reopens the record, then adds an addendum "wrong vehicle selected" on the `vehicle` field
- **Then** the edit is refused 409 `record_sealed_regulated`, the reopen is refused, the addendum succeeds with `records.packaddendum.added`, and the original stays

### FLT-37-AC4: the signature completes the PM, a different person's seal cannot
- **Given** a one-person fleet at Depot North where the inspector is the only scheduling user, and TRK-101's PM with `completion_sources`
- **When** Luis signs an all-pass report with `inspection_date` 2027-03-02
- **Then** the PM cycle completes in the same transaction with hard maximum 2028-03-02, `records.periodic.certified` and `scheduling.pm.completed_by_record` exist, and a later seal by another approver is refused 409 `pm_completion_by_record`

### FLT-37-AC5: double signature is refused (concurrency)
- **Given** two browser tabs of the inspector with the same open report
- **When** both submit the sign request together
- **Then** exactly one signature is stored; the other answers 409 `slot_already_completed`; one `records.periodic.certified` row exists

### FLT-37-AC6: isolation with negative control
- **Given** Alpha's report, an administrator of organization Bravo and an Alpha user outside Depot North
- **When** each calls the sign route for the report id
- **Then** both get 404 with the same body as an unknown id and no `record_signature` row is written; negative control NC1 (Alpha inspector reads the record) and NC2 (Alpha inspector signs, 200)

### FLT-37-AC7: audit is atomic
- **Given** a complete report
- **When** the audit writer fails during signing in a test
- **Then** no signature, lock, PM completion or retention stamp exists (all rolled back together)

## Deferred

None. Verification of the AI and rule bars on every regulated Fleet type is end to end in R5 (FLT-54, FLT-55).
