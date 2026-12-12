---
id: SAF-49
title: "Program review list"
module: "Pack A Safety (SAF, Module F1)"
priority: Should
phase: run12
slice: "F1"
round: "R2"
status: Resolved
source: "F1 file row SAF-49 (Should, Pack-2); CG G1; G3 grounding SAF-49"
tag: PARTIAL
decisions: ["Addendum S18", "Addendum S5 (b), (f)", "Addendum S21 (incident wiring in R6)", "Addendum S25", "Addendum S26", "Addendum S27", "Addendum S23", "SFD7", "PMS-22"]
owner-overlap: "SAF-48 (problems noted), SAF-11 and SAF-66 (incident log, R6), PEN-13 (pack record registry), PMS-22 (reminders), RPT-16/RW-CM-06 (permit register stub)"
screens: ["Permit program review list (scr-prm-review, existing report list pattern)", "Pack record list and detail for permit_program_review (existing, PEN-13 screens)"]
components: []
---

# SAF-49 - Program review list

## Requirement

Full source text: "**Program review list.** Each canceled confined-space permit with noted problems, and each permit by date, appears on a review list. The safety coordinator records a program review done within 1 year after each entry (per source 1910.146(d)(14)) with the permits reviewed and the changes made. An incident type \"unauthorized entry\", \"hazard not covered by the permit\", \"prohibited condition detected\", or \"injury or near-miss during entry\" (SAF-11) adds the permit to the list at once. The review uses the PMS-22 reminder service."

## Grounding

Tag: PARTIAL. REUSE: live compliance report `cmp_permits` with `cancel_reason`, pack record registry and `PackRecordService`, `app.reminder_log` claim table, the report stubs. NET-NEW: the list source with problems and review state, the review record type, the reminder item type, the incident add (R6).

- `cmp_permits` lists by state with `p.cancel_reason`, no template filter, no problems, no reviewed state: `Reporting/ComplianceReports.cs:70-73,164-177`.
- `PermitRegister = "cmp_permit_register"` stub (`Available: false`, `ComplianceReports.cs:68-69`) and `NotBuilt("RW-CM-06", "Permit log", ...)` (`ReportCatalog.cs:181-182`): the named extension points.
- Pack record registry `app.pack_record` (M089) with `fields_schema`, `status_list`, `signature_level`; `PackRecordService` (`Retention/PackRecordService.cs`).
- Reminder claim table and dedupe: `PermitService.cs:~505`, `Run4PmGeneration.cs:126`; item types widened to `work_order_permit` and `controlled_document` by `M099:206-210`.
- No incident record in the repo (grep `incident`, `near_miss` in record types `system-seed.json:204-330`).

SAF findings: (i) F1 says "each entry" but the engine has permits, not entries (one permit may cover many entries); the anchor built is the permit activation. (ii) "problems noted" does not exist until SAF-48g. (iii) the incident record is built in R6, so the incident add is wired there.

## Design

Rulings: S18 (pack record type `permit_program_review` per site, reminder one year after each entry through PMS-22, incident add wired in R6, RW-CM-06 implemented), S5 (b), (f). RS: permits are regulated records; export.

- Pack record type `permit_program_review` (manifest key from S1; PEN-13 tables): site-scoped, regulated true, closing status `closed`, signature level simple, meaning `program_reviewed`, locked on signing (S5f). Fields: `reviewed_on` (date, required), `reviewer` (user_ref, required), `period_from`, `period_to` (date, required), `changes_made` (text, required, "none" allowed). The permits reviewed are `pack_record_link` rows (record to permit, S5b); `closed` needs at least one link, 422 `review_needs_permits`. Retention: "none stated", default keep.
- List source: report definition `cmp_permit_register` (replaces the stub, RW-CM-06 implemented, a manifest report definition per S25): one row per permit of templates with `program_review_months` set; columns permit number, template, subject, site, issued, cancelled, cancelled by, problems noted (yes or no, text visible to the same readers as the permit), listed because (`problems`, `incident`, `by_date`), reviewed in (record number and date or blank), review due date. Filters site, template, date range, "needs review". The list reason `incident` reads `pack_record_link` rows from a `safety_incident` record to a permit; in R2 the source is ready and empty until R6 (SAF-11, 66) writes the links.
- Reminder (PMS-22): `program_review_months` (12 on the starter confined-space version) sets due date = `issued_at` + 12 calendar months in the site time zone. A daily sweep claims one `app.reminder_log` row per permit (new item type `permit_program_review`, CHECK widening in the R2 migration) and sends ONE notice per site per day (count and link to the list) to holders of the Safety Coordinator role template (S22) at the site, manifest notification type `permit_program_review_due` (S26). A permit already linked to a closed review record is skipped. Audit `workorders.permit.review_reminder_sent`.
- Endpoints: `GET /permits/review-list` (`.Requires(Areas.Reports, Actions.View)`, site scoped; reuses the compliance report route family if the Developer finds the report route simpler); review records use the existing `/pack-records` routes (`pack_records.create`, `edit`, `sign`) with link rows added by `POST /pack-records/{id}/links`.
- Screens: `scr-prm-review` as the report list; review record on the existing Pack record detail.
- Audit: `records.packrecord.created`, `.closed`, `records.packsignature.signed` (existing); no new table.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Walter Fontaine [SME]: "reviewed" must name which permits and what changed; a signed review with an empty list is the failure to prevent.
- Priya Nair [SME]: problem text on a cancelled permit can name people; the list must apply the same site and role visibility as the permit.

## Acceptance

### SAF-49-AC1: list shows the permit with problems and by date

- **Given** cancelled permit "P-0021" (cancelled 2027-03-02, `problems_noted` "Atmosphere alarm at 09:20") and "P-0023" cancelled 2027-03-09 with no problems, at Plant 1
- **When** the safety coordinator opens the review list for 2027-03-01 to 2027-03-31
- **Then** both appear, P-0021 with reason `problems`, both with "review due" 2028-03-02 and 2028-03-09 (issued date plus 12 months) and "reviewed in" blank

### SAF-49-AC2: record a review with permits and changes

- **Given** the list above and coordinator Ines Gauthier with `pack_records.create` and `sign` at Plant 1
- **When** she creates a `permit_program_review` on 2027-12-15 with period 2027-01-01 to 2027-12-15, links P-0021 and P-0023, changes_made "Added a second gas meter check", and signs
- **Then** the record is `closed` and locked, the list shows "reviewed in" the record for both permits, and a later edit is 409 `record_sealed` with the addendum route offered

### SAF-49-AC3: review without permits is refused (negative)

- **Given** a draft review record with no linked permit
- **When** the coordinator signs it
- **Then** 422 `review_needs_permits` ("Link at least one permit that was reviewed"); no signature row

### SAF-49-AC4: reminder one year after the entry

- **Given** P-0021 issued 2027-03-02 08:10 America/Chicago and not yet reviewed
- **When** the sweep runs on 2028-03-02 at 06:00 and again at 07:00
- **Then** one claim row and one notice (to Ines, type `permit_program_review_due`) exist, the second run adds none, and the audit has one `workorders.permit.review_reminder_sent`

### SAF-49-AC5: tenant and site isolation with negative control

- **Given** the P-0021 review list of Alpha, a Bravo administrator, and an Alpha user whose sites exclude Plant 1
- **When** each calls `GET /permits/review-list` and opens the review record id
- **Then** Bravo and the out-of-site user see no row and the record id answers 404 (same body as unknown); NC1 the coordinator at Plant 1 sees both rows (200), NC2 the coordinator creates a review record (201)

### SAF-49-AC6: incident add (wired in R6)

- **Given** R6 is built and a `safety_incident` of type "unauthorized entry" linked to P-0023
- **When** the list is opened
- **Then** P-0023 shows reason `incident`; in R2 a fixture link row proves the list query reads it

### SAF-49-AC7: audit in the same transaction

- **Given** the audit writer fails while the review is signed
- **When** Ines signs
- **Then** no signature and no closed status exist

## Deferred

The incident types (SAF-11, 66) and the write of the incident-to-permit link are built in R6 (S18, S21); the R2 build proves the list reads the link rows. Owner: Developer, R6.

## Resolution (Run 12 R2)

- Evidence (commits on feature/20261116-wrenchwell-run12): R1 review fixes 2a616a3c; schema 2b640d84 (M119, M120; F668) and M121 in da1e494d; red tests by the QA Engineer subagent before the code 4adb440b (R2b), ea814c5b (R2c), 9fae3bb2 (R2e); code da1e494d (permit engine), 4357adae (board, offline, review, F683 retention), 24d5f24f (permit screens), ba219ab1 (R2e fixes and restored structural rules); E2E fb88706b and its UI-only signing amendment.
- Suites: integration INT/Run12 337/337 at R2c plus R2e 6/6 and Run12.R2*+R1Guard 118/118; permit/hold 365-419, seal/closeout 178, clock 249, retention 115, feed 176, signing 60; structural sweep of every class scanning Permit/Work files green after the fixes; unit 2435; frontend 2159/2159; mobile 920 passed; E2E run12-r2 chain and desktop/phone green with UI signing, run12-r1, run3-r4b, route-sweep-r6 green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Incident add to the review list (S18) is wired in R6 with the incident record. F684: the system never creates a review record; a problem permit is linked at cancel only to an open review, otherwise listed as needing review. The orchestrator closes after merge.

- Disposition marker: live-auth-owed - the daily program review reminder (Worker job) is proven by integration tests only; not observed live on the Developer stack.
