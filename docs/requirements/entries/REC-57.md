---
id: REC-57
title: "Pack reports (awaiting, signers, failed signings, credential events, access reviews, verification runs, inspection copies; signatures by signer from R3)"
module: "Pack D Regulated electronic records (REC)"
priority: Should
phase: run15
slice: "F3"
round: "R4"
status: Resolved
source: "F3 file row REC-57; grounding G3 (REC-57); Addendum PD1, PD7, PD17"
tag: PARTIAL
decisions: ["PD1", "PD7", "PD17", "D38", "RPT-19"]
owner-overlap: "REC-38 (verification run table, R1), REC-40 (signature search, R3), REC-35 (access review, R3), REC-47 and REC-48 (training and policy columns), REC-36/37 (inspection copies, R3)"
screens: ["reports (eight regulated_records.* definitions)", "dashboard (three tiles)"]
components: ["seven IPackRowSource classes (RecordsReportRows.cs in Retention and Identity) plus R3's pack_signatures source", "PackReportSources.Served", "report_definitions and dashboard_tiles (pack content)", "IPackRowSourceFiltered, IPackRowSourceExport, IPackRowSourceTruncation", "RegulatedRecordsRegistration"]
---

# REC-57 - Pack reports

## Requirement

Reports appear with the pack: signatures by signer, meaning and date; records awaiting signature; signers with permission, identity attestation, training and last credential events; failed signing attempts; credential events (resets, deauthorizations, aging); access reviews; verification results over time; inspection copies produced. Acceptance (F3): each report lists its filters and the "as of" time; a tile whose data is not set up says "not set up" (RPT-19). Priority: Should (Pack-1). Source: RPT-16 (copy); RPT-19; S11 11.10(d); SME:WF, PN.

## Grounding

Tag: PARTIAL (tile and "not set up" REUSE; row sources NET-NEW). Re-read on main 6bc2978c.

- A pack declares `report_definitions` and `dashboard_tiles` as data; the definition's `source` must be a served code (`Reporting/PackReportingHandlers.cs:172-179`); `IPackRowSource` with optional filter, export and truncation interfaces (`Reporting.Contracts/PackRowSources.cs:11-52`); Healthcare registers its sources in `Hosting/HealthcareRegistration.cs:22-39` (the model). A tile of kind `dataset_flag_count` over a report with no rows reads "Not set up" (`Reporting/PackDashboardPage.cs:136-200`).
- Existing facts to read: `app.record_signature`, `app.record_slot_assignment` (the pending query at `PackDashboardPage.cs:216`), `user_identity_attestation`, qualifications, `external_account`, `session.started_at` (no last sign-in column), audit rows `records.signature.refused`, `records.signature.attempt_failed`, `identity.qualification.signing_blocked`, `security.*` (`Audit.Contracts/AuditContracts.cs:53-77`), `export.requested`, `reporting.packet.created`.
- From other rounds: `app.signature_verification_run` (R1, M265; columns started_at, finished_at, trigger, checked_count, verified_count, mismatch_count, first_mismatch, hash_alg_counts), the signature search source `pack_signatures` and report `regulated_records.signatures_by_signer` (R3, REC-40), the access review as pack records of type `access_review` (R3, REC-35), inspection-copy and credential-control events (R2, R3).

## Design

- Seven row sources (R3 builds the eighth, signatures by signer), filters (as-of, from, to, signer text, meaning, status), a 5000-row cap with `Truncated`, CSV export with `reports.export`. R3's `pack_signatures` needs `reports.view` plus `pack_records.view`; `pack_awaiting_signature` needs `pack_records.view` and exclude hidden record types and unreadable sites; the other six need `audit.view` (D38, PD7). Row sources write nothing.
- Columns and sources are in the spec section 4.8. The signers report carries `training_gap` and `policy_ack_missing` (REC-47, REC-48) and lists sign-only external accounts with scope and expiry (REC-52). The access reviews source returns no rows (so a tile on it reads "Not set up") until R3's `access_review` record type is in the content; no tile is built on it.
- Three tiles: training gap, policy acknowledgment gap, last verification mismatches. No tile for awaiting signatures (a zero count reads "Not set up").
- Gated by the pack switch (PD1): with the pack off the reports are not listed and the tiles read "Not set up".

## SME lens notes

AI persona lenses, not experts; no compliance sign-off. Inspector lens (IB): an inspector asks "who can sign, were they trained, what failed, when was it last verified"; the signers and verification reports answer those without a spreadsheet [SME]. Privacy lens: credential event rows name people; limiting them to `audit.view` holders is a conservative ruling for Owner (RS-5).

## Acceptance

### REC-57-AC1: each report lists filters and the as-of time; signers report shows gaps
- **Given** Lakeview Plant (Alpha, synthetic), the pack on, Dana Ortiz (signer, no training, policy revision 2 not acknowledged, attested), Sam Reyes (sign-only external account), and Priya Shah with `audit.view`
- **When** Priya runs `regulated_records.signers` with as-of today and the signatures report filtered by signer name and by Dana's user id
- **Then** the signers report lists Dana with `training_gap` true and `policy_ack_missing` true and Sam with his scope and expiry; both reports show their filters and the as-of time; the name filter matches the stored printed-name snapshot and the user-id filter matches the same signer; a status filter `content_changed` lists only signatures whose record version moved

### REC-57-AC2: hidden types, unreadable sites and counts never leak; a tile with no data says "Not set up" (negative controls)
- **Given** a record type hidden from Ravi Menon by a visibility rule, a signature on a record at site South Line that Ravi cannot read, and the pack switched off at site North Line
- **When** Ravi (with `pack_records.view` only) runs the signatures and awaiting reports, a user without `audit.view` opens the failed signings report, and the dashboard renders with no `access_review` record in the content
- **Then** the hidden-type and South Line rows are absent and no count includes them; the failed signings report answers 403 without an existence oracle; the training gap tile shows a figure only when the signers report has rows, and any tile of a switched-off site reads "Not set up"

### REC-57-AC3: tenant isolation and read-only replay
- **Given** Alpha's reports and Nadia Cole, administrator of organization Bravo with `audit.view`
- **When** Nadia runs each of the eight reports (seven here, plus R3's signatures report), and Priya runs the same report twice at the same as-of
- **Then** Nadia sees only Bravo rows (none from Alpha, no Alpha count); the two runs return identical rows and write no audit row and no table row; the CSV export of the failed signings report carries the same rows and the as-of time

## Resolution (Run 15 R4)
Resolved in the Run 15 R4 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R4 STOP IDLE); evidence: tests REC57_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
