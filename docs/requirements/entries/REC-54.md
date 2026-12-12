---
id: REC-54
title: "Protected exports required by the customer"
module: "Pack D Regulated electronic records (REC)"
priority: Should
phase: run16
slice: "F3"
round: "R6"
status: Deferred
source: "F3 file row REC-54 (S11 11.30; PLT-21; PLT-31; CG11); Run 15 entry REC-54 (status Open, not built); grounding Run 16 G4; Addendum PD1, PD10, PD16, PD30; Run 16 scope section 1 L"
tag: PARTIAL
decisions: ["PD1", "PD8", "PD10", "PD16", "PD30", "PEN-49", "RS-R6-1"]
owner-overlap: "REC-36 (export forms), REC-37 (set copies), REC-55 (deferred origin proof), PD8 protected pack setting pattern, PEN-49 protected download"
screens: ["regulated-records/settings", "records/exports", "reports/packets"]
components: ["pack_settings item regulated_records.require_protected_export (regulated_records content 1.0.5)", "PackSiteSettingService (reuse: draft, second-administrator approve, withdraw)", "ProtectedExportRule in Wrenchwell.Data (new, shared)", "ExportService.DownloadAsync and RecordPacketService.DownloadAsync (call the rule)", "ExportProtectionService / POST /exports/{id}/protected-file (reuse, unchanged)", "IRefusalAudit.WriteRequiredAsync", "event export.protection.refused", "frontend protected-download dialog (exports.ts, packets.ts)"]
---

# REC-54 - Protected exports required by the customer

## Requirement
A customer can require that exports of Part 11 style records are encrypted with a key or passphrase the licensee holds, that download links expire, and that the manifest travels with the file. Acceptance (F3): an encrypted export cannot be opened without the key; an expired link is refused; the manifest verifies. Should (Pack-2). Effort M, risk Medium. Packs ship structure: the setting defaults to off and the pack states no policy. The product never certifies compliance and never calls the HMAC a digital signature.

## Grounding
Re-read on main 9601c810 (G4 section 2). Built: AES-256-GCM, PBKDF2 600000, 16-character minimum, manifest in the encrypted zip with its HMAC, one `export_protection` row and `export.protection.applied` per protected download (`Modules.Exports/ExportProtection.cs:32-37, 75, 82`); route `POST /exports/{id}/protected-file` (`Api/Endpoints/R7Endpoints.cs:37`). Missing: the customer cannot REQUIRE it. Corrections to Run 15: the plain routes are `GET /exports/{id}/download` (`RecordsEndpoints.cs:140`, `ExportService.cs:718`) and `GET /exports/{id}/file` (`RecordsEndpoints.cs:133`, `RecordPacketService.cs:518`); the web has no protected-download screen (`features/records/exports.ts:101,172`, `features/reports/packets.ts:187`); the setting route has no operation id (`PackDR2Endpoints.cs:35-36`).

## Design
- Setting `regulated_records.require_protected_export`, bool, default false, `protected: true`, verb `pack_records.administer` (regulated_records content 1.0.5). Changed only through the existing draft, second-administrator approval and withdraw routes (person only; reason 3 to 500; drafter cannot approve).
- On (the organization value true, or any site value true at a site where the pack is on; pack off everywhere: ignored): a plain download of any export manifest or record packet answers 409 `protection_required`, serves no byte and writes one `export.protection.refused` row in its own unit through `IRefusalAudit.WriteRequiredAsync` (a failed insert is a 500). The check runs after visibility, readiness and expiry and before the download audit row and the bytes. The protected route is unchanged. Report CSV exports (422 `export_not_protectable`) are not covered.
- Frontend: a lazy dialog on the exports and packets screens (passphrase of 16 characters or key; "Your organization holds this key. The product cannot recover it."); the plain link stays when the setting is off.
- No migration. Rules, imports, sync, API keys and AI cannot change the setting (existing `regulated_action_person_only` guard).

## SME lens notes
AI persona lenses, not experts; no compliance sign-off. Records lens: the customer holds the key and the product cannot recover it; the setting screen says so [SME]. Security lens: the HMAC is a message authentication code, not a digital signature; no label says otherwise [INF]. Widening to every export (not a manifest scan) is the conservative choice (RS-R6-1).

## Acceptance

### REC-54-AC1: plain download refused when required, protected download works
- **Given** organization Alpha (synthetic) with the setting approved by a second administrator, a finished export manifest E-1 and a finished record packet P-1, and Dana Ortiz with `records.export`
- **When** Dana downloads E-1 and P-1 through the plain routes, then requests each protected with a 16-character passphrase, and a second person without the passphrase tries to open a saved file
- **Then** both plain routes answer 409 `protection_required` with no bytes and one `export.protection.refused` row each (Dana's id, export id, no content), the protected downloads work and decrypt with the passphrase, one `export_protection` row and one `export.protection.applied` row exist per protected download, and the second person cannot open the file; with the setting off the plain routes serve as before

### REC-54-AC2: tenant isolation and a non-person actor (negative)
- **Given** Alpha has the setting on, organization Bravo (Nadia Cole, administrator) has it off, and an API key and an automation rule act for Alpha
- **When** Nadia reads, drafts and approves Alpha's setting and downloads a Bravo export plainly, and the API key and the rule each draft the setting
- **Then** Nadia's reads and changes answer 404 with the same body as an unknown id and change nothing, her Bravo plain download works (control: Alpha's Dana still gets 409), and the key and the rule are refused 403 `regulated_action_person_only` with one `records.regulatedaction.refused` row each in its own unit and no draft row

### REC-54-AC3: race and a refusal that cannot be lost
- **Given** a draft D-1 of the setting by Dana and Wei Chen (second administrator) approving it twice at once, with a plain download running at the same instant
- **When** both approvals and the download execute, and then the refusal-audit insert is forced to fail on one more plain download
- **Then** exactly one approval wins and the other answers 409 `setting_not_draft`, the download follows the committed value (200 before the approval commits, 409 after), the forced audit failure answers 500 and never a clean 403 or 409 without its row, and the drafter's own approval attempt is 409 `approver_must_differ`

## Deferred (Run 16, Orchestrator ruling 2026-12-05)
- Optional round R6 is NOT-GO (Orchestrator ruling after the R5 STOP IDLE at a8e11da8; reason: time and repeated pauses; R6 was optional). No code, no migration and no acceptance cases in this run; the item stays deferred to a later run.
