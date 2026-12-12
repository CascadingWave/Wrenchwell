---
id: REC-06
title: "Same controls as the record"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R1"
status: Resolved
source: "F3 file row REC-06; grounding G1 (REC-06)"
tag: REUSE
decisions: ["PD17 (audit rows never purged)", "PD10 (refusal audit is a 500 if unwritable)", "WOM-30 (addendum)", "Run 9 R3 (frozen tables)"]
owner-overlap: "REC-05 (the manifestation), REC-13 (creation guards), REC-50 (addenda only, R4), REC-39 (audit retention, R3)"
screens: []
components: ["tg_a_record_signature_frozen (M089:188)", "tg_a_signature_content_frozen (M095:63)", "retention record types record_signature and signature", "AuditEntry.Signature fields", "AddAddendumAsync"]
---

# REC-06 - Same controls as the record

## Requirement

**Same controls as the record.** The manifestation items are covered by the audit trail, the retention stamp and the access rules of the record they sign. No user, including an administrator, can edit them; a correction is an addendum (WOM-30). Priority: Must (Pack-1). Source: S11 11.50(b); WOM-30; PLT-22; SME:WF. Acceptance (F3): an API or screen attempt to change the printed name, time or meaning of an existing signature is refused and logged.

## Grounding

Tag: REUSE (tests only). Re-verified on main 6bc2978c.

- No edit path: `app.record_signature` grant is SELECT and INSERT only and a BEFORE UPDATE OR DELETE trigger rejects every change (`Data/Migrations/Sql/M089_PackRecords.sql:187-188`); `app.signature_content` the same (`M095:63`); `app.signature` allows only the signed to superseded move (M038:106-115, not re-read). No service issues an UPDATE of these tables.
- Retention and access: record types `record_signature` (follows `pack_record`) and `signature` (follows `work_order`) are regulated and not purged (`system-seed.json:222,329`); signatures are read under the record's visibility (`Retention/RecordSigning.cs:632-640`, `LiveAsync :844`); the signing audit row carries signature fields in the hash-chained row (per grounding, `Audit/AuditWriter.cs:174-214`).
- Correction is an addendum: `PackRecordService.AddAddendumAsync` (`:~600`), WOM-30 for work orders.
- G1 gap: "refused and logged" is by absence of a route; the database refusal is not audited by the application. Not changed in R1; the test proves the refusal and the absence of any route.

## Design

- No code change. The round adds the proving tests and the structural pin that no route or service in `Retention`, `Work` or `Api` issues an UPDATE or DELETE against the signature tables (scan with a planted control, the style of `Run9RoundR3Tests.cs:385-409`).
- The new columns of M264 and the new run table inherit the same refusal.

## SME lens notes

AI persona lenses, not experts; no compliance sign-off. Records lens (Walter Fontaine persona): "no user, including an administrator" is tested by trying as the administrator, not by reading code [SME]. Security lens: the control is the database, not a role check.

## Acceptance

### REC-06-AC1: change and delete of a signature are refused for the application role
- **Given** a signed slot of record `RR-1` and the application database role `ww_app` in Alpha's context
- **When** the harness runs `UPDATE` on `signer_name_printed`, `signed_at`, `meaning`, `meaning_label`, `signed_content` of `app.record_signature`, `DELETE` of the row, and `TRUNCATE`
- **Then** each UPDATE is refused WW001, the DELETE 42501 (no grant), the TRUNCATE refused by `tg_reject_truncate`, and the row is unchanged; the same for `app.signature_content` and, outside the supersede move, `app.signature`

### REC-06-AC2: no route reaches the row, and an administrator has none (negative control)
- **Given** Mara Quinn, administrator, and the route table
- **When** Mara calls every route that names a signature (verify, as-signed, list, slot, certification) with a body that carries `signerName`, `signedAt` or `meaning`, and a structural scan reads every writer
- **Then** none changes a stored signature (the body fields are ignored or refused 422), and the scan finds no UPDATE or DELETE of the signature tables outside the supersede move of `app.signature`; a planted writer is flagged

### REC-06-AC3: the correction is an addendum and the audit trail shows the attempt
- **Given** the signed, locked record `RR-1` and an error found in a field
- **When** Dana adds an addendum with a reason and a request tries the status or field edit route
- **Then** the edit is refused (locked) with one `records.regulatedaction.refused` row naming the actor kind, the addendum is stored and the signature still verifies; org B (Nadia Cole) cannot see or insert signature rows of Alpha under Bravo's context (`NC1_` own rows visible, `NC2_` own insert passes, foreign refused by the policy)

## Resolution (Run 15 R1)
Resolved in the Run 15 R1 commit on feature/20261129-wrenchwell-run15 (see Podium-ModuleStatus.md / dev_status R1 STOP IDLE for the sha); evidence: tests REC06_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
