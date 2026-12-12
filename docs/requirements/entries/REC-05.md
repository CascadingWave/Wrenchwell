---
id: REC-05
title: "Manifestation content: printed name, date and time, meaning"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R1"
status: Resolved
source: "F3 file row REC-05; grounding G1 (REC-05, suspected defect 3); Addendum PD6"
tag: PARTIAL
decisions: ["PD6", "PD20 (device time is evidence only)", "D33", "Run 9 R3 (K520 trigger)"]
owner-overlap: "REC-06 (frozen row), REC-07 (every readable form), REC-08 (meaning list, retire), REC-02 (same migration M264), REC-41 (time, R3)"
screens: ["pack-detail signatures table", "sig-verify (verification tab)", "pack record print"]
components: ["M264 meaning_label (record_signature)", "RecordSigningCore.View(s, liveLabel)", "RecordSignatureService (4 insert sites)", "SignatureService (meaning_label exists)", "structural scan: every writer sets MeaningLabel"]
---

# REC-05 - Manifestation content

## Requirement

**Manifestation content.** Every signature on a Part 11 style record stores and shows: the printed name of the signer, the date and time the signature was executed, and the meaning. The printed name is a snapshot taken from the user's full-name field at the moment of signing, so a later name change does not alter an old signature; the user ID is stored beside it. Date and time are server time (REC-41). Priority: Must (Pack-1). Source: S11 11.50(a)(1) to (3); WOM-51; SME:WF. Acceptance (F3): sign as "A. Smith"; rename the user "A. Jones"; the old signature still shows "A. Smith", the original time and meaning; the audit trail shows the rename.

## Grounding

Tag: PARTIAL. Re-verified on main 6bc2978c.

- Printed name snapshot: `signer_name_printed` set from the ceremony result (`Retention/RecordSigning.cs:416`, `Work/SignatureService.cs:246`); time is the database clock (`DbClock.NowAsync`, `RecordSigning.cs:416`); device time is stored apart (`client_time`, `M095:454-461`, per grounding). The row is frozen (`M089:187-188`).
- Meaning: the record signature stores the CODE (`Meaning = rule.MeaningCode`, `RecordSigning.cs:416`); the work-order signature stores id and label (`SignatureService.cs:172`, per grounding).
- DEFECT D3: the displayed label of a pack signature is read live: `label` at `RecordSigning.cs:433,468` and `labels` at `:636-640,650`; `ConfigListService` allows relabelling a list value (per grounding). The meaning of an old signature can change on screen after a relabel.

## Design

- M264 adds nullable `meaning_label text` (1 to 200 when set) to `app.record_signature`; written at every insert site (slot `:416`, record-level `PackRecordService.cs:685`, certification `:1213`, permit slot `:1260`) from the label read in the same request; the audit payloads gain `meaning_label`.
- `RecordSigningCore.View` returns `s.MeaningLabel ?? liveLabel`; views flag a null snapshot (`meaningLabelSnapshot: false`, rows before M264). The print, packet (new `meaning_label` column) and export read the column.
- A structural scan fails the build when a file that inserts a signature does not set `MeaningLabel` (planted-omission control).
- Name and time need no code: tests only. Rows before M264 cannot be backfilled (frozen).

## SME lens notes

AI persona lenses, not experts; no compliance sign-off. Records lens (Walter Fontaine persona): an approver changes her surname on Tuesday; an auditor on Friday asks for her March approvals; the snapshot must answer under both names [SME]. Meaning "responsibility" retired in April must still read in March records [SME].

## Acceptance

### REC-05-AC1: a renamed signer's old signature keeps the old name and time
- **Given** Alpha, fixture record `RR-1` and Lena Park (full name "L. Park") signs slot 2 at 10:00 server time while her device clock reads 11:00
- **When** an administrator renames Lena "L. Parker" and Sam Reyes reads the signature list, the print and the packet
- **Then** every output shows "L. Park", the server time 10:00 and the original meaning; the audit trail shows the rename; the stored client time (11:00) is shown apart as device evidence only

### REC-05-AC2: a relabelled meaning does not rewrite an old signature (red first, defect D3)
- **Given** slot 2 of `RR-1` signed with meaning code `approval` and label "Approved"
- **When** an administrator relabels the list value "Authorised" and Sam reads the signature list, the as-signed view, the print and the packet; then a new record `RR-2` is signed
- **Then** `RR-1` shows "Approved" in all four, `RR-2` shows "Authorised", and the work-order signature control (which already stores its label) still shows its stored label; today the pack views show "Authorised" for `RR-1`

### REC-05-AC3: the snapshot is written at every insert site and cannot be changed (negative control)
- **Given** one signature each by slot, record-level, certification and permit slot paths, and the owner-context harness
- **When** the harness tries to UPDATE `signer_name_printed`, `meaning` and `meaning_label` of each row, and the structural scan runs over a planted writer that omits `MeaningLabel`
- **Then** every UPDATE is refused WW001, every row has a non-null label, and the scan flags the planted writer

### REC-05-AC4: tenant isolation and replay
- **Given** Alpha's signature ids and Nadia Cole of Bravo; Bravo renames a user who shares the same display name
- **When** Nadia reads and verifies an Alpha signature id, and Dana signs the same slot twice with one operation id
- **Then** Nadia gets the same 404 as for a random id and Bravo's rename touches no Alpha row; the replay returns the first signature and writes no second row

## Resolution (Run 15 R1)
Resolved in the Run 15 R1 commit on feature/20261129-wrenchwell-run15 (see Podium-ModuleStatus.md / dev_status R1 STOP IDLE for the sha); evidence: tests REC05_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
