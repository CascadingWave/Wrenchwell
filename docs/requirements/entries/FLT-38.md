---
id: FLT-38
title: "Documentation on the vehicle: printable report and sticker summary, only from an all-pass report"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R3"
status: Resolved
source: "F4 file row FLT-38 (F4-E); grounding G3 (FLT-38)"
tag: PARTIAL
decisions: ["Run 13 Addendum FL17", "Run 13 Addendum FL1", "Run 13 Addendum FL16", "Run 13 Addendum FL28", "PLT-38"]
owner-overlap: "PLT-38 (branding print header), FLT-36 and FLT-39 (report and pass state), FLT-21 (records site for the entity address), FLT-16 and FLT-56 (identification), FLT-50 (packet carries the report output, R4)"
screens: ["Pack record print and sticker summary (new lazy print page on the existing print pattern)"]
components: []
---

# FLT-38 - Documentation on the vehicle

## Requirement

**Documentation on the vehicle.** The product generates a printable inspection report and a short **inspection summary for a sticker or decal** with: date of inspection; name and address of the entity where the report is kept (set per site, with branding PLT-38); information uniquely identifying the vehicle if it is not clearly marked; and a statement that the vehicle passed an inspection. The summary can be printed only from a report whose components all show pass (FLT-39). The physical sticker and its placement are outside the product. Extension point: PLT-38, PLN-11 (print).

Priority (F4 file): Must (Pack-1)

Source (F4 file): REG [V] 396.17(c)(1), (c)(2)(i) to (iv); CORE PLT-38; SME:TB

Open question (F4 file): none

## Grounding

Tag: PARTIAL. REUSE: branding header, site address, QR labels, the print-page pattern, the audited certificate-print pattern. NET-NEW: a generic pack record print route driven by layout data, the "all components pass" guard, the per-vehicle records entity.

- Licensee name and logo `GET /branding/print-header` (`Api/Endpoints/ConfigEndpoints.cs:44`, `SettingsService.PrintHeaderAsync :239`, PLT-38); site address `app.site.address_line1/2` (`M003_LocationsSitesFiles.generated.sql:77-78`); QR SVG `codes.QrSvg` (`Work/PermitService.cs:1250-1253`, `Labels/LabelService.cs`).
- Print pattern: one page per record family with `window.print()` (`frontend/.../checklists/chk-inspection-record.ts`, `permits/permit-print.ts`, `safety/procedure-print.ts`); certificate with an audited print event `InspectionCertificationService.CertificateAsync :75-119` writing `records.inspection.certificate_printed` (`InspectionR12Contracts.cs:19`).
- The Safety certificate is type-specific (`type.Code != InspectionR12Values.InspectionType` throws NotFound, `InspectionCertificationService.cs:~78`); there is no generic pack record print and no "print only when all components pass" guard. Not found by searching `/print`, `/certificate`, `/label` routes (only permit, procedure, SDS, qualification, PO, WO, scheduling csv, inspection certificate).

F4- findings:
- F4-FLT-38a: F4 cites "PLN-11 (print)": PLN-11 is the schedule board print (`PlanningPrint.cs`, `/scheduling/print.csv`), not a record print. The pack record print is new on the permit print pattern.
- F4-FLT-38b: the sticker statements are recorded text only; the product prints a summary and "the physical sticker is outside the product" (consistent with the pack rule).
- F4-FLT-38c: the print header is organization-level; "entity where the report is kept, set per site" is met by the licensee name from the header plus the address of the vehicle's records site (FLT-21 `records_site`, else the vehicle's site) with an optional per-record override `report_kept_by` (FLT-40 field).

## Design

- Generic route in `PackRecordEndpoints.cs` (group `/pack-records`): `GET /pack-records/{id}/print` (full report) and `GET /pack-records/{id}/summary` (sticker summary), permission `pack_records.view`, site scope, `.Requires(...)` on each. Layout key `print_template` (pack data): field codes and label strings for the report, a `summary` block (date field, entity source, identification fields, statement string key) and a guard `all_components_pass` (the same reader as FLT-39: every component of the latest linked set passes). The pack ships structure and label strings only; no sticker standards text; the statement string is `unverified` (FLT-09) and the page never uses the word "compliant" (it prints "passed inspection on" and "valid through").
- Content of the summary: inspection date (the root report date; follow-up dates listed when the set passed through follow-ups), entity (header licensee name plus records-site address, or `report_kept_by`), identification (company number, serial number, make and year from the report's snapshot), the passed statement, and "valid through" when a derived validity row exists (FLT-39). QR: the record's QR label (`codes.QrSvg`) pointing at the signed-in record page, not a public page.
- Refusals: the summary is refused 409 `summary_requires_signed_report` when the report is not signed and 409 `summary_requires_all_pass` (body lists the failing component labels) when any component's latest result is fail; the full report prints for any viewer, marked "not signed" while open.
- Frontend: lazy route `features/pack-records/pack-record-print` (web first, bundle budget unchanged, strings in a lazy strings file), button on the record detail; reuse of the print stylesheet pattern, no novel design.
- Audit (same transaction as the response is built): new `records.packrecord.printed` (record id, kind `report` or `summary`, user, set date range). Retention: none new. RS (export, privacy): the page carries the vehicle identification and the licensee name; viewing is `pack_records.view` at the record's site only.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: the sticker is outside the product; what the product must do is refuse to print "passed" for a vehicle that did not and never say "compliant".
- Walter Fontaine [SME]: a print is a copy of the record; it must say which record, who printed it and when, and the print must be in the audit trail [INF].

## Acceptance

### FLT-38-AC1: the summary prints from an all-pass signed report (source acceptance)
- **Given** a signed report for TRK-101 dated 2027-03-02 with every component `pass`, licensee name "Alpha Freight Co.", Depot North address "410 Levee Rd", company number "T-101", serial "1FUJ-4417", make and year on the snapshot
- **When** Luis Ortega (`pack_records.view`) opens `GET /pack-records/{id}/summary`
- **Then** the page shows inspection date 2027-03-02, "Alpha Freight Co." with "410 Levee Rd", the identification fields, the passed statement and "valid through 2028-03-02", plus a note that the physical sticker is outside the product; one `records.packrecord.printed` row (kind summary) is written

### FLT-38-AC2: a failed component blocks the summary (negative)
- **Given** a signed report where "Tires" is `fail` and no follow-up exists
- **When** the summary is requested
- **Then** the answer is 409 `summary_requires_all_pass` listing "Tires"; the full report print still opens and is audited as kind report; an unsigned open report answers 409 `summary_requires_signed_report`

### FLT-38-AC3: a follow-up pass makes the set printable, with both dates
- **Given** the failed report of AC2 and a signed follow-up dated 2027-03-20 where "Tires" passes
- **When** the summary is requested for the original report id
- **Then** it prints, shows 2027-03-02 and the follow-up date 2027-03-20, and "valid through 2028-03-02"

### FLT-38-AC4: no word "compliant", no standards text (pack rule)
- **Given** the shipped strings and the rendered pages
- **When** a structural test scans both
- **Then** no string or page contains "compliant" and no shipped label contains standards text or an appendix A component name

### FLT-38-AC5: isolation with negative control
- **Given** Alpha's report, a user of organization Bravo and an Alpha user outside Depot North
- **When** each requests print and summary
- **Then** both get 404 with the same body as an unknown id and no `records.packrecord.printed` row is written for them; negative control NC1 (Alpha user prints, 200) and NC2 (Alpha user prints the full report, 200)

### FLT-38-AC6: the print event is atomic
- **Given** a summary request
- **When** the audit writer is forced to fail in a test
- **Then** the answer is an error and no page is returned (no unaudited print)

## Deferred

None. The physical sticker and its placement are outside the product by the source row.
