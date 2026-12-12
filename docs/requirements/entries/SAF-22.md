---
id: SAF-22
title: "Point-of-work access to the pinned procedure (panel, QR scan, print, offline copy)"
module: "Pack A Safety (SAF, Module F1)"
priority: Should
pack_tag: "Pack-1 online; offline with 1b"
phase: run12
slice: "F1"
round: "R1"
status: Resolved
source: "F1 file row SAF-22 (F1-B); grounding G2 (SAF-22)"
tag: PARTIAL
decisions: ["Run 12 Addendum S8", "Run 12 Addendum S28", "Run 12 Addendum S29", "PEN-35", "PEN-37", "WOM-26", "AST-19"]
owner-overlap: "WOM-26 (panel), AST-19 and PEN-35 (documents), Run 8 offline cache (M202 offline_document_mark), SAF-20 (pin), SAF-17 (links)"
screens: ["Procedure print page", "Work order safety panel (existing, open-procedure link)", "Scan result (existing, procedures list)"]
components: []
---

# SAF-22 - Point-of-work access to the pinned procedure (panel, QR scan, print, offline copy)

## Requirement

**Point-of-work access.** The technician can open the pinned procedure revision from the work order safety panel, from the asset's QR scan, and as a printable page that shows the revision number and effective date. The page shows "newer revision approved" when one exists. **Pack-1: web, online.** The offline copy follows 1b (AST-19): an offline copy shows its revision and sync time, and warns when the device has not synced since a newer revision was approved. The written procedure can be exported for inspection (also needed for 1910.333(b)(2)(i)).

Priority (F1 file): Should (Pack-1 online; offline with 1b)

Source (F1 file): CORE AST-19, WOM-26, MOB-12; REG [V] 1910.333(b)(2)(i) Note (written copy available for inspection); SME:RT, WF

Open question (F1 file): none

## Grounding

Tag: PARTIAL. REUSE: panel chip, document read, QR scan resolve, offline document marks. NET-NEW: procedure list on scan, printable page, newer-revision warning on the offline copy.

- Panel: the lockout item shows title and `(revision N)` and `newerRevisionExists` `Modules.Work/WorkOrderSafetyPanel.cs:194`, `frontend/.../wo-safety.ts:59`; file read `DownloadAsync(documentId, revisionNo)` `Documents.cs:213`.
- Scan: `GET /scan/resolve` `.Requires(Areas.Assets, Actions.View)` `Api/Endpoints/LabelEndpoints.cs:44` returns `ScanResult(... Holds, AsOf)` `Modules.Labels.Contracts/LabelContracts.cs:64`; no document field. Linked documents exist at `GET /assets/{id}/documents` `AssetRecordEndpoints.cs:22`.
- Print: not found by `print` in `features/documents` or `wo-safety.ts` (only labels print). No export packet row.
- Offline: `app.offline_document_mark` `SQL/M202`; `MobileSyncService.cs:102` selects `Revision = d.CurrentRevisionNo ?? 0`; Run 8 manifest shows the current revision; no "not synced since a newer revision" warning (not found by `newer` in Mobile).

SAF findings:
- SAF-22a: F1 cites MOB-12; offline documents are M202 (MOB-06 per its header).
- SAF-22b: document Q&A is not in the code (SAF-23).

## Design

- Server half (this run): `ScanResult` gains `procedures[]` (document id, title, kind, current approved revision number and effective date, `newerRevisionApproved` false when current equals the pin) from live `document_link` joined to controlled documents of a `procedure` kind; permission unchanged (`assets.view`). Panel: the lockout item links to the pinned revision file and to the print page; `newerRevisionExists` uses approved revisions only (SAF-20).
- Print page `safety/procedures/:id/print?rev=N` (`documents.view`): header (identifier, title, revision, effective date), the energy sources, isolation point table and the six sections as read-only text, plus "A newer revision (3, effective 2027-04-12) has been approved" when one exists; carries the notice (SAF-12). Opening it writes `assets.documentrevision.printed` (revision, user, work order id if given).
- Export for inspection (also 1910.333(b)(2)(i)): the same page as PDF through the existing printable-output pattern, `GET /documents/{id}/revisions/{n}/export` (`documents.view`), audited `assets.documentrevision.exported`.
- Offline copy (ruling S28, Run 8 cache): the mobile manifest for a work order's procedure items carries `revisionNo`, `effectiveDate`, `syncedAt` and a computed `newerRevisionApproved` flag; the server compares at each sync. The device shows revision and sync time and "newer revision approved, sync before use" when the flag is true. Server fields are built here; the native app change is limited to the procedure view and the permit gate (R2), and the `/mobile` unit suite runs when touched.
- Audit: `assets.documentrevision.printed`, `assets.documentrevision.exported`. Retention: existing audit record types. RS: export (a regulated written copy leaves the system as a file), isolation.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Rosalie Thibodeaux [SME]: scan the machine, see the procedure; no search, no menus, with gloves on.
- Walter Fontaine [SME]: a printed copy must show its revision and date, or a stale copy on a wall looks official.

## Acceptance

### SAF-22-AC1: open the pinned revision from panel, scan and print (source acceptance)
- **Given** WO-1042 pinned to revision 3 of "LOTO-PRESS-3" (effective 2027-04-12) and Press 3's QR label
- **When** Luis scans the label and opens the print page on 2027-04-13
- **Then** the scan result lists "LOTO-PRESS-3, revision 3, effective 2027-04-12"; the print page shows "Revision 3" and "Effective 2027-04-12" at the top and the isolation points; `assets.documentrevision.printed` is written

### SAF-22-AC2: newer revision banner
- **Given** WO-1043 pinned to revision 3 and revision 4 approved 2027-04-20
- **When** the technician opens the panel and the print page of revision 3
- **Then** both show "A newer revision (4, effective 2027-04-20) has been approved"; the pin is unchanged (SAF-20); a draft revision 5 produces no banner

### SAF-22-AC3: offline copy shows revision and sync time (server half)
- **Given** a device whose last sync was 2027-04-18 09:00 holding revision 3, and revision 4 approved 2027-04-20
- **When** the device syncs on 2027-04-21 and, in a second case, does not sync
- **Then** the manifest after the sync carries revision 4 or `newerRevisionApproved` true with `syncedAt` 2027-04-21; the unsynced device still shows revision 3 with its sync time 2027-04-18 and (client rule) the warning; the manifest fields exist and are unit-tested server side

### SAF-22-AC4: no procedure or no access (negative)
- **Given** Press 9 with no linked procedure and a user without `documents.view`
- **When** the user scans Press 9 and requests the print page
- **Then** the scan result has an empty `procedures[]` (no error); the print request is 403; a print request for a revision that does not exist is 404

### SAF-22-AC5: tenant and site isolation with negative control
- **Given** Alpha's procedure, an Alpha user outside Plant 1 and a Bravo user
- **When** each requests the print page and the export
- **Then** both get 404 with the unknown-id body; NC1 (Alpha Plant 1 user, 200) and NC2 (same user exports, 200)

### SAF-22-AC6: audit in the same transaction
- **Given** an export request with the audit writer forced to fail
- **When** it runs
- **Then** no file is returned (the export fails with the audit); on success one `assets.documentrevision.exported` row names the user and revision

## Deferred

- Native app rendering of the offline procedure view and the real-device check (airplane mode, gloves): Run 8 client half, built with the permit gate in R2; owed human check (ruling S29).
- Document Q&A answering by quote only: the AIF-14 feature is not built; recorded in SAF-23.

## Resolution (Run 12 R1)

- Evidence (commits on feature/20261116-wrenchwell-run12): schema 4ec39949 (M113-M117), red tests by the QA Engineer subagent before the code 7eff7288 (R1b), 0fc6d563 (R1c), 51a0d8e8 (R1d), 035c8ec8 (R1f), 3b52f37b and d2afaa4d (R1g, R1h); code 6a675bf9 (R1b loader and notices), 9df0a2a2 (R1c guard, links, entries, lock, role templates), fcb3c16a (R1d procedures, M118), d850c5ec (R1e screens), 4b5a61ee (R1f layout views), 86a5a7b2 and the R1h fix (R1g, R1h); E2E 8ef8c6b7.
- Suites: backend unit 2381/2381; integration INT/Run12 191/191 plus siblings (records, signing, documents, qualifications, review tasks, permissions, packs, visibility) green; structural Run12 R1b-R1f and the guarded shards green; frontend 2135/2135; mobile 901 passed; E2E run12-r1 green on the Developer stack (counts in dev_status.md R1).
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Owed human check: offline copy and device behaviour on a real device (F548, S28). The orchestrator closes after merge.
