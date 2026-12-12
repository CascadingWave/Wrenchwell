---
id: REC-08
title: "Meaning list: slot-fixed meaning, no free text, retire not delete"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R1"
status: Resolved
source: "F3 file row REC-08; grounding G1 (REC-08, suspected defect 4); Addendum PD6"
tag: PARTIAL
decisions: ["PD6", "RC8 (retire date by slot rule effective_to)", "PLT-36", "Run 9 R3 (slot rules)"]
owner-overlap: "REC-05 (label snapshot keeps old meanings readable), REC-02 (meaning list as pack data), REC-09 (signing screen picks the meaning), REC-23 and REC-27 (R2)"
screens: ["pack-detail record-level sign dialog (select, was free text)", "slot sign dialog"]
components: ["PackRecordService.SignVisibleAsync meaning check", "RecordSignatureService.SignSlotAsync retired check", "ConfigListService (Signature meaning list)", "GET signature-policy meanings[]", "manifest key signature_meanings"]
---

# REC-08 - Meaning list

## Requirement

**Meaning list.** The pack ships the meanings named in the source as examples (review, approval, responsibility, authorship) plus customer-defined meanings, as configuration (PLT-36). A signature slot on a record type fixes its meaning; the signer cannot type free text as the meaning. A meaning in use is retired, not deleted, with an effective date. Priority: Must (Pack-1). Source: S11 11.50(a)(3); PLT-36; SME:WF. Acceptance (F3): a slot labeled "approval" always stores "approval"; retiring a meaning keeps old signatures readable; a retired meaning is not offered on new slots. Open question Q12 (which meanings quality teams use) stays with counsel; the list is configurable data.

## Grounding

Tag: PARTIAL. Re-verified on main 6bc2978c.

- Meaning list as pack data: manifest key `signature_meanings` (list of codes) materialized by `Retention/PackContentMaterializer.cs:119`; list name `Signature meaning` (`Data/HandWritten/Run9R3.cs:267`); add, relabel, reorder, make inactive, no delete (`Config/ConfigListService.cs:93-103`).
- A slot fixes the meaning: `rule.MeaningCode` is stored and a client meaning that differs is refused 422 `signature_meaning_not_allowed` (`Retention/RecordSigning.cs:277-280`).
- DEFECT D4: the record-level path (a type with no slot rules) takes free text, 1 to 200 characters, and stores it (`Retention/PackRecordService.cs:666-667,685`; the dialog input at `frontend/.../pack-detail.ts:248-250`).
- GAP: slot signing does not check that the slot's meaning value is still active (`RecordSigning.cs:279-280`); `SetActiveAsync` is immediate and has no date.

## Design

- Record-level path: the meaning must be the code of an ACTIVE value of the "Signature meaning" list (case-insensitive), else 422 `signature_meaning_not_allowed`; stored value is the code; the 200-character check stays. The dialog becomes a select filled from `meanings[]` of the policy read. Records signed earlier with free text keep their stored text.
- Slot path: after the client-meaning check, an inactive slot meaning is refused 422 `signature_meaning_retired` naming the meaning, audited `records.signature.refused` in its own unit; no signature row.
- Retire with a date: the slot rule's `effective_to` (frozen table allows it) carries the date; list value retire stays immediate (RC8). Old signatures keep their stored code and, after REC-05, their stored label.
- Content: the four example meanings as pack data; an existing core value is kept, a pack never relabels one.

## SME lens notes

AI persona lenses, not experts; no compliance sign-off. Records lens (Walter Fontaine persona): "responsibility" retired in April must still read in March records [SME]. Planner lens: a technician must pick a meaning from a short list; typing a sentence at the bench is how wrong meanings are recorded [SME]. Which meanings a plant uses is its quality team's call (F3 Q12): this is configurable data, not shipped text.

## Acceptance

### REC-08-AC1: a slot always stores its own meaning
- **Given** slot 2 of the fixture type labelled `approval` and Lena Park as signer
- **When** Lena signs with no meaning, then with meaning `approval`, and in a second attempt on another record with meaning `review`
- **Then** the first two store `approval`; the third is refused 422 `signature_meaning_not_allowed` with no row

### REC-08-AC2: a retired meaning is refused on new signing and old signatures stay readable
- **Given** record `RR-1` signed with `approval` and an administrator who sets the list value inactive
- **When** Lena tries to sign slot 2 of new record `RR-2` and Sam Reyes reads `RR-1`
- **Then** the new signing is refused 422 `signature_meaning_retired` naming "Approved", one `records.signature.refused` row exists, `RR-1` still shows its meaning and label, and the picker does not offer the retired value

### REC-08-AC3: free text on the record-level path is refused (red first, defect D4)
- **Given** a no-slot fixture type `rr_test_note` at `simple` level and Dana Ortiz
- **When** Dana posts `POST /pack-records/{id}/sign` with meaning "I approve this and accept the risk", then with an inactive code, then with the active code `acknowledged`
- **Then** the first two are refused 422 `signature_meaning_not_allowed` and write no signature, the third stores `acknowledged` with its label snapshot; today the free text is stored as the meaning

### REC-08-AC4: customer meanings and isolation
- **Given** Mara adds a customer meaning "Lab release" in Alpha, and Nadia Cole is administrator of organization Bravo
- **When** Nadia lists Alpha's meaning list, tries to add a value to it, and Dana signs with "Lab release"
- **Then** Nadia sees only Bravo's list and her write targets Bravo only; Alpha's signature stores `lab_release` (or the code assigned) and its label

### REC-08-AC5: concurrent retire and signing
- **Given** a signer mid-dialog on slot 2 and an administrator retiring the meaning at the same instant
- **When** both requests arrive together
- **Then** the outcome is one of two: the signature is written with the stored label (retire later), or refused `signature_meaning_retired` (retire first); never a signature without a label and never a half state

## Resolution (Run 15 R1)
Resolved in the Run 15 R1 commit on feature/20261129-wrenchwell-run15 (see Podium-ModuleStatus.md / dev_status R1 STOP IDLE for the sha); evidence: tests REC08_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
