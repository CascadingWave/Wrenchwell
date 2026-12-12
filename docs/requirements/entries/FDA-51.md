---
id: FDA-51
title: "Availability for official review (auditor role, 24 hours)"
module: "Pack D Food F2 (FDA)"
priority: Must
phase: run15
slice: "F2"
round: "R8"
status: Resolved
source: "F2 row FDA-51; grounding G5 (FDA-51); Addendum PD29, PD16; HR25; spec R8 4.3"
tag: REUSE
decisions: ["PD29","PD16","HR25","RC11 of Run 13b","PLT-19","PLT-24","PLT-31","RPT-17"]
owner-overlap: "FDA-52 (the packet), FDA-48, FDA-56, FDA-57 (records stay readable after pack-off)"
screens: ["admin/identity/external-accounts", "records/export", "reports/packets"]
components: ["Auditor baseline role (as built)","AllAreas() food area (RC3)","external_read account (view only)","IP allow-list (PLT-19)","structure tests"]
---

# FDA-51 - Availability for official review (auditor role, 24 hours)

## Requirement

A read-only auditor role can see all pack records for the facility and nothing else. Every pack record can be exported with its audit data. The source says records may be offsite if retrievable and provided onsite within 24 hours, and electronic records count as onsite if reachable from an onsite location. The product target is far shorter: the audit packet in under one minute for a core-size record. In hosted mode the plant's network and any IP allow-list must permit access from the plant. Acceptance (F2): an auditor-role user exports a calibration history with audit data; the access and the export are audited; a test confirms access from a plant-side address when an allow-list is on. Priority: Must (Pack-1). Source: 21 CFR 117.315(c), 117.320 (citation only); PLT-24, PLT-31, RPT-17. The time limit is the product's target, not the source's.

## Grounding

- Staff Auditor baseline: view on every area and export on audit, records, assets, locations, work orders, scheduling, inventory, purchasing, reports (`Tenancy/TenantProvisioning.cs:66-100`, re-read). A new area is appended to `AllAreas()` to give the Auditor view (same file, re-read; `Food` is absent from `AccessContracts`, R5 adds it, RC3).
- External `external_read` accounts hold the view verb only (`Identity.Contracts/IdentityR4Contracts.cs:134-138`, re-read); HR25 and RC11 keep them without export (stricter than F2, disclosed).
- Exports write their own audit event before streaming (`Data/ExportPlan.cs:10-14`, per grounding, not re-read); plant IP ranges (`Api/Endpoints/IdentityAccessEndpoints.cs:78-84`, per grounding, not re-read).

## Design

- No new code beyond appending the area if R5 did not. Structure tests only.
- Ruling for Scott (PD29): keep external auditors view-only; the staff Auditor role satisfies the F2 word "export"; a person delivers a staff-requested packet, or a staff-assisted screen share is the documented default. The 24-hour source limit is the customer's, the product target is the packet budget (foreground at 2,000 rows or fewer, 60 s target for three years at one site, 250 MB cap).
- Records stay readable and exportable after the Food pack is off (HR16).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Records lens (Walter Fontaine persona): can you produce it, and can anyone have edited it; the audit trail travels with the export [SME]. IT lens placeholder (no field experience): the plant's network and allow-list are the customer's to configure.

## Acceptance

### FDA-51-AC1: an Auditor exports a calibration history with audit data
- **Given** Cedar Valley Foods (organization Alpha, synthetic), site Plant 1 (America/Chicago), the Food pack on, instrument T-101 with three calibration records, and Ravi Menon with the staff Auditor role at Plant 1
- **When** Ravi opens the calibration history and exports it with audit data
- **Then** the export contains all three records with values and the audit trail, an export audit row is written before bytes are served naming Ravi and the scope, and the page access is audited; Ravi has no edit control anywhere

### FDA-51-AC2: plant-side address with an allow-list on
- **Given** the organization's IP allow-list lists the plant range 10.20.0.0/16 and Ravi's team is bound to it
- **When** Ravi signs in and exports from 10.20.4.9, then from 203.0.113.7
- **Then** the first succeeds; the second is refused at sign-in by the allow-list with the existing refusal and an audit row, and no export row is written for it

### FDA-51-AC3: an external auditor account cannot export (negative)
- **Given** an external_read account for an outside inspector, scoped to Plant 1 and the calibration record types, expiring in 7 days
- **When** the account reads records, then calls the export route and the packet route
- **Then** reads in its scope work; both export calls are 403; an account beyond its expiry cannot sign in; no grant beyond `view` can be saved on its role

### FDA-51-AC4: tenant isolation with a control
- **Given** Alpha's records and Nadia Cole (Administrator of organization Bravo) with Auditor role in Bravo
- **When** Nadia's auditor reads and exports Alpha's instrument by id
- **Then** 404 with the same body as unknown and no export row for Alpha; control: Ravi exports Alpha's, 200

### FDA-51-AC5: replay: a repeated export is one audit row per call
- **Given** the same export requested twice with the same operation id and once more later
- **When** all three calls complete
- **Then** the first two answer the same job or file and write one export audit row between them, the later call writes its own row; no row is lost

## Resolution (Run 15 R8)
Resolved in the Run 15 R8 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R8 STOP IDLE); evidence: tests FDA51_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
