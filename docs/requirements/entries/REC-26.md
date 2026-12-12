---
id: REC-26
title: "Customer certification letter reference in the document register"
module: "Pack D Regulated electronic records (REC)"
priority: Should
phase: run15
slice: "F3"
round: "R2"
status: Resolved
source: "F3 file row REC-26 (S11 11.100(c)); grounding G2 (REC-26)"
tag: REUSE
decisions: ["RD1", "PD1"]
owner-overlap: "REC-01 (R1 pack notice and settings screen), REC-58 (R9 signed controlled documents)"
screens: ["pack settings (regulated_records)", "controlled documents"]
components: ["ControlledDocumentService", "config_lists pack content (Controlled document type)", "pack settings read model"]
---

# REC-26 - Customer certification letter reference

## Requirement

**Customer certification letter reference.** The pack gives the customer a place in the document register to store the date and a copy of its own signed certification described in 11.100(c), and a note of who holds the original. The product does not send anything to FDA. Acceptance: a document type "e-signature certification" exists; its date shows on the pack settings screen. Priority: Should (Pack-1). Source: 11.100(c). Where to submit is counsel's question (Q8).

## Grounding

Tag: REUSE (data) plus one small read.

- Controlled document register with revisions (`Modules.Assets/ControlledDocuments.cs:23`, entity `Data/HandWritten/Run9R5.cs:132`); types are the list "Controlled document type" (`Modules.Config/Seed/baseline-config.json:174`); admin-added values allowed. Reminders exist (`ControlledDocumentReminders`, per grounding).
- Pack content can ship lists: `config_lists` handler (`Modules.Config/PackConfigLists.cs`, key `config_lists`). Whether it adds a value to an existing baseline list is not verified (O2 of the spec).
- No outbound call exists; `NoEgressAndNoLicenceTests` pins it (per grounding).

## Design

- Pack content value `e_signature_certification` ("e-signature certification") in the "Controlled document type" list, provisioned at switch-on; if the handler cannot extend the baseline list, the same value is provisioned by the path `PackContentMaterializer` uses for the identity verification method list (`:24`, per grounding).
- The pack settings read gains `certificationLetter { documentId, effectiveDate, holderNote }` (the effective revision of the newest document of that type the caller can read; null when none). The note of who holds the original is the document's description field.
- No outbound call; the screen says the customer files its own letter.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Records lens (Walter Fontaine persona): the register holds the customer's own letter and date; the product must not imply it filed anything [SME]. Platform lens (Priya Nair persona): reuse the register, do not build a second document store [SME].

## Acceptance

### REC-26-AC1: the type exists and its date shows
- **Given** Alpha switching the pack on, and an administrator registering a controlled document of type "e-signature certification" with a revision effective 2027-04-12 and a description "Original held by Quality, cabinet 3"
- **When** the pack settings screen is read
- **Then** the type exists after switch-on, `certificationLetter` shows the document id, the date 2027-04-12 and the holder note, and no outbound call is made

### REC-26-AC2: tenant isolation with a control
- **Given** Alpha's certification document and Nadia Cole of organization Bravo, whose register has none
- **When** Nadia reads Bravo's pack settings and asks for Alpha's document id
- **Then** `certificationLetter` is null for Bravo and the Alpha id answers 404; control: Alpha's reader sees the date

## Resolution (Run 15 R2)
Resolved in the Run 15 R2 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R2 STOP IDLE); evidence: tests REC26_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
