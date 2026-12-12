---
id: FDA-42
title: "Closure and addenda"
module: "Pack D Food (FDA)"
priority: Must
phase: run15
slice: "F2"
round: "R7"
status: Resolved
source: "F2 file row FDA-42 (WOM-30; PD20; DI2; SME:WF); grounding G5 (FDA-42); Addendum PD28, PD10"
tag: REUSE
decisions: ["PD28", "PD10", "PD1", "PD20", "DI2", "S27"]
owner-overlap: "FDA-39 and FDA-40 (record types), FDA-41 (draft), FDA-36 (review record locks the same way), FDA-56 (R8, automation limits test over every actor kind)"
screens: ["pack-records/:id (closed record, addendum form)"]
components: ["layouts of fda_corrective_action, fda_correction, fda_record_review", "RegulatedActorGate", "PackRecordService (record_sealed_regulated, addenda)", "IRefusalAudit"]
---

# FDA-42 - Closure and addenda

## Requirement

**Closure and addenda.** A closed corrective action or correction is locked. Changes are dated addenda with a reason. It cannot be reopened. A rule or import cannot close, sign or reclassify it. Acceptance (F2): an attempt to edit a closed record is refused and the addendum path is offered; the audit shows the actor type. Priority: Must (Pack-1). Source: WOM-30; PD20; DI2; SME:WF.

## Grounding

Tag: REUSE (data and tests). Re-verified on main 6bc2978c.

- A closed sealed regulated record: a status move or reopen answers 409 `record_sealed_regulated` with one refusal row per attempt in its own unit (`Retention/PackRecordService.cs:420-432,586-600`; code `Retention.Contracts/PackRecordContracts.cs:52`). G5 names `record_sealed`; that code is for a non-regulated closed record (spec RC12).
- Addenda only after close: `seal.AddendaOnlyAsync` and the addendum route (`PackRecordService.cs`, `POST /pack-records/{id}/addenda`, `Api/Endpoints/PackRecordEndpoints.cs:63`). The person-only gate covers create, edit, status, sign, addendum, entry, link and slot actions (`Retention/PackRecordR12Support.cs:278-289`).
- A regulated type must carry a layout or it keeps the older codes (`PackRecordR12Support.cs:268-272`); every R7 type ships one.

## Design

- No new service. Layouts set `regulated true`, `lock_on_signing`, `locked_status`, closing statuses, and `module_statuses ["reclassified"]`.
- The refusal body for an edit or status move on a closed record names the addendum path. Every actor kind (rule, import, sync, API key, service account, AI, system under a person's id) is refused with exactly one audit row carrying the actor kind; an audit row that cannot be written makes the answer a 500, never a clean 403 (PD10).
- Open build check: the final-signature lock must evaluate `required_for_status`; if not, add the existing check to the lock path with the red test first.
- Tests pin the real codes and cover the three R7 types.

## SME lens notes

AI persona lenses, not experts; no compliance sign-off. Quality lens (Walter Fontaine persona): "who changed it, when and as which kind of actor" must be answerable from the audit alone, so the actor kind is on every refusal row [SME]. Floor lens (Rosalie Thibodeaux persona): a refused edit must say where to go (the addendum), not just "no" [SME].

## Acceptance

### FDA-42-AC1: edit of a closed record is refused and the addendum path is offered
- **Given** Alpha Foods, site Plant 1, a closed corrective action CA-0011 (signed, sealed) and Lena Ruiz with edit rights
- **When** Lena edits `what_happened` and then moves the status back to `open`
- **Then** both calls answer 409 `record_sealed_regulated` with a body that offers the addendum path, nothing changes, and one `records.regulatedaction.refused` row per attempt is written with Lena's actor kind `user`

### FDA-42-AC2: a dated addendum with a reason works, reopen does not
- **Given** CA-0011 and Lena
- **When** Lena posts an addendum "Lot list corrected after supplier call" and then calls reopen as an administrator
- **Then** the addendum is stored dated with the reason and the original fields unchanged; reopen answers 409 `record_sealed_regulated` and writes one refusal row; the record is never reopened

### FDA-42-AC3: no automated actor can close, sign, edit or reclassify (negative)
- **Given** an automation rule, an import batch, a sync caller, an API key, a service account and an AI assistant
- **When** each tries to edit, set status, sign and add an addendum on CA-0011 and on an open correction
- **Then** every call is refused 403, exactly one audit row per attempt carries the actor kind, no record changed, and no approval queue entry exists

### FDA-42-AC4: replay and concurrency on close
- **Given** an open corrective action with both slots ready, and two devices of Priya Nair and Lena
- **When** both sign the verification slot at the same instant and an addendum is posted during it
- **Then** exactly one signature is stored and the record closes once; the other call answers 409 `slot_signed`; the addendum is stored after the close; a repeated signed call with the same operation id answers the stored result

### FDA-42-AC5: tenant isolation with a control
- **Given** Bravo's administrator Nadia Cole, Ravi Menon scoped to site Plant 2, and CA-0011 at Plant 1
- **When** each reads CA-0011, posts an addendum and attempts an edit
- **Then** both get 404 with the same body and nothing changes; control: Lena at Plant 1 reads it, 200

## Resolution (Run 15 R7)
Resolved in the Run 15 R7 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R7 STOP IDLE); evidence: tests FDA42_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
