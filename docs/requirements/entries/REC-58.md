---
id: REC-58
title: "Controlled documents with author, reviewer and approver signatures"
module: "Pack D Regulated electronic records (REC)"
priority: Should
phase: run16
slice: "F3"
round: "R6"
status: Deferred
reason: "Not data only as Run 15 claimed. A document revision carries exactly one approval signature (unique index M115, frozen) and the ordered-slot signing with OutOfOrder exists only for pack records. Author and reviewer blocks need a new approval gate, approver separation, a blocks view and a page on the Part 11 signing path: effort L, risk High (signatures, RS class). Stays deferred."
source: "F3 file row REC-58 (S11 11.50, 11.70, 11.10(k); WOM-52; CG16); Run 15 entry REC-58; grounding Run 16 G4 section 5; Addendum PD30; Run 16 scope section 1 L"
tag: NET-NEW
decisions: ["PD6", "PD7", "PD11", "PD30", "D16", "RS-R6-3"]
owner-overlap: "REC-08 (meaning list), REC-14 (view as signed), REC-27 (per-meaning permission), REC-46"
screens: ["documents/:id/revisions/:rev"]
components: ["not built"]
---

# REC-58 - Controlled documents with author, reviewer and approver blocks (DEFERRED)

Status: Deferred in Run 16 (optional round R6, verdict STAY DEFERRED). No code, no migration, no acceptance cases in this run.

## Requirement
Documents in the register can be approved by revision with the same signature manifestation and linking as other records; an approved revision is never edited, a change is a new revision; an approved revision shows author, reviewer and approver blocks with name, time and meaning; a new revision starts unapproved. Should (Pack-2).

## What is already built (do not rebuild)
Revision approval with one signature, frozen and superseded revisions (`tg_document_revision_frozen`), new revision starts unapproved, the approver differs from the draft writers (`Assets/Documents.cs:331, 581-603`), the signature manifestation and as-signed view for the approval (Run 15 R1), document kinds with a header record type (`Assets/Procedures.cs:60,109`; kinds `energy_control_procedure`, `hcf_fire_control_plan`).

## Evidence for the deferral (re-read, G4 section 5)
- One signature per revision: `ux_record_signature_document_revision (org_id, document_revision_id)` in `M115_RevisionSignaturesDocumentKinds.sql:33` (frozen migration); written by `Retention/ProcedureHeaders.cs` `SignRevisionAsync`; a second signature is 409 `AlreadyApproved`.
- Ordered slots with `OutOfOrder` (409) live in `Retention/RecordSigning.cs:464` for pack records signed by slot; the generic sign and close of a procedure header answer 409 `procedure_route_required` (`PackRecordService.cs:484, 719`), and the approval locks the header.
- The kind validation names one meaning (`Packs.Contracts/PackManifestValidation.cs:939-950`); `header_record_type` is read by the loader (`Assets/PackContentHandlers.cs:88-94`), not validated there (RC-R9-1 confirmed).

## What would be needed (for a later run)
A required-slots precondition in the approval (`ProcedureApprovalAsync`, `Documents.cs` near line 410), separation of the approver from the slot signers, a combined blocks view (header slot signatures plus the revision signature through view-as-signed), a revision page, and content (header type with author and reviewer slot rules, layout, kind). Alternative for Scott (RS-R6-3): keep the single approver signature as built.

## SME lens notes
AI persona lenses, not experts; no compliance sign-off. Document control lens: three blocks are what an inspector expects on a procedure; one approver alone is thin for validation documents [SME]. Wording would say "recorded signature", never "compliant".

The orchestrator lists the row at Gate 5 under deferred items with the reason above.
