---
id: HCF-41
title: "Time-limited auditor access: view-only, no export, audited extension"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Should
phase: run13b
slice: "R4/H"
round: "R4"
status: Resolved
source: "F6 file row HCF-41 (WOM-41, PLT-13, PLT-15, PLT-16, PLT-22); grounding G4 (HCF-41); Run 13b Addendum HR25, HR26 (RS)"
tag: PARTIAL
decisions: ["HR25", "HR26", "HD5", "PEN-33"]
owner-overlap: "HCF-40 (packet is not available to the account), HCF-42, HCF-39 (access log retention), R1 role templates"
screens: ["External accounts admin (existing)", "Access log print view (new)", "Pack screen: staff-assisted note"]
components: ["ExternalAccountService (Identity/ExternalAccounts.cs:19, ExtendAsync :78)", "role template hcf_auditor", "PackRecordSupport scope (Retention/PackRecordSupport.cs:47-53)", "external_account.mfa_required (M310 conditional)"]
---

# HCF-41 - Time-limited auditor access: view-only, no export, audited extension

## Requirement

**Time-limited auditor access.** A site administrator can create a named read-only auditor account with an expiry date and time, a site scope, a record-type scope limited to this pack's types, MFA, and an access log the hospital can print. The account is deactivated, not deleted, at expiry. Ruling HR25: the built role is view-only, so there is NO export at all (stricter than F6, which allowed export with a logged reason; disclosed). Staff-assisted screen share is the default and needs no account.

Priority (F6): Should (Pack-1). Source (F6): WOM-41, PLT-13, PLT-15, PLT-16, PLT-22; SME:PN, WF.

## Grounding

Tag: REUSE account, PARTIAL scope and log. F6 gap HG5 is stale. `app.external_account` kind `external_read` (expiry, site ids, record type codes, date range, role: `Data/HandWritten/Run9R3.cs:97-117`, `Run9R4.cs:100-108`); `Identity/ExternalAccounts.cs:19`: person-only invite, at least one site and one pack record type (`:49`), record date range required, mandatory expiry within `external_account.max_lifetime_days`, role must be view-only (`:56`), access ends at end of the expiry day, a job deactivates (never deletes), `ExtendAsync :78` audited with reason and reactivates an expired account. Scope narrows PACK records only (`Retention/PackRecordSupport.cs:47-53`). Detail reads are audited for `audit_reads` types (`Data/Setup/SystemSeeder.RecordTypes.cs:96,149`). Forced MFA on external accounts: not found by `mfa` in `ExternalAccounts.cs`; platform MFA keys are in `Identity/MfaAndSessions.cs:56`.

## Design

- DATA: role template `hcf_auditor` (view verbs only; no `records.export`, no `reports.export`); the HCF record types are the account's record-type scope.
- CODE: (a) `GET /external-accounts/{id}/access-log` (`users.administer` at the account's sites, audited read, printable) over the audit viewer, no table; (b) MFA: verify whether the platform already forces a factor for every sign-in; if not, `external_account.mfa_required boolean NOT NULL DEFAULT true` (M310, additive) read by sign-in; (c) extension stays an audited action, reason 10 to 500, never a second account; two simultaneous extensions: second 409.
- Disclosed: the account sees what a view-only role sees at its sites (assets, orders, documents by role) plus the scoped pack records. The packet and every export answer 403.
- Tenant: foreign account id 404; another organization's account cannot be extended.

## Acceptance

### HCF-41-AC1: An auditor sees scoped records and nothing else of the pack
- **Given** an account for Surveyor Lee Park (synthetic) with site Main Hospital, record types `hcf_agency_inspection`, `hcf_agency_finding`, `hcf_plan_checklist`, date range 2026-01-01 to 2026-11-27, expiring 2026-12-04
- **When** Lee signs in and lists pack records at Main Hospital and at North Annex
- **Then** Lee sees the three types at Main Hospital within the range, nothing from North Annex (empty, not an error), and detail reads of audited types write `records.packrecord.viewed` rows

### HCF-41-AC2: No export at all
- **Given** the same account
- **When** Lee calls the site packet request, the generic export route and a report export
- **Then** each answers 403 with no file and one refusal row; no export of any kind is reachable

### HCF-41-AC3: Extension is audited and reactivates the same account
- **Given** the account expired at end of 2026-12-04
- **When** Hannah Pruitt extends it to 2026-12-06 with reason "Survey continues" on 2026-12-05
- **Then** the same account is active again until the end of 2026-12-06, one extension audit row carries reason and actor, no second account exists; Lee's first sign-in after expiry had failed with the expired answer

### HCF-41-AC4: Access log prints exactly the reads
- **Given** Lee read 5 records on 2026-12-03
- **When** Hannah reads the access log for the account
- **Then** 5 rows with record type, record id, instant, and kind; reading the log writes one audit row; the print view carries no patient data keys

### HCF-41-AC5: Invite rules
- **Given** Hannah invites an external account
- **When** with no site, no record type, no expiry, an expiry beyond the max lifetime, a role holding `records.export`, and a non-pack record type, each in turn
- **Then** each is 422 with its reason; a valid invite is 201

### HCF-41-AC6: Cross-org and replay
- **Given** Bravo's administrator and an unknown uuid, and an extension sent three times with operation id OP-41
- **When** they read, log-read or extend Alpha's account
- **Then** 404 with one identical body; one extension and one audit row for the replay; NC1 Alpha's Hannah 200; NC2 Bravo's own account 200

### HCF-41-AC7: MFA decision pinned
- **Given** the decision made at build (policy already forces a factor, or M310 flag)
- **When** Lee signs in without an enrolled factor
- **Then** Lee cannot reach any record until a factor is enrolled; the test records which mechanism enforces it

## Deviations and open points

Ruling for Scott: MFA enforcement on external accounts is verified at build and disclosed; if the platform policy already forces it, M310 is not created. Auditors never export (HR25).

## Build notes (Run 13b R4)

Resolved in round R4 (commit 3c10cb10 red-first tests and the R4 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR4*Tests.cs, HealthcareFx13bTests.cs, Tests.Structural/Run13bRoundR4Tests.cs and Run13bFx13bTests.cs (FX13b-7, 8 and 9 are test-stability items edited in the named tests; FX13b-10 regenerated the data dictionary). Forks F1560 to F1565 in the run status file.
