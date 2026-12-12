# Wrenchwell: Business Requirements (Draft v0.1) - Module C: Assets and Locations

**Companion to** Modules A and B. Source tags: **CMP n/4** (vendor pages, `cmms-competitor-landscape.md`), **RES n** (user-feedback research), **REG** (a collected regulation; see `Regulations\analysis\`), **SME:xx** (AI persona opinion, session 04), **INF** (inferred), **DEC** (decision register). All priorities are proposals. Not legal advice.

## C1. Locations and asset structure (AST)

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| AST-01 | A **location tree** (site, building, floor or area, room; depth set by the licensee). Every site has an address, coordinates, a time zone and an optional contact The site time zone is effective-dated: a change is recorded with the date it takes effect, earlier results keep the zone they used, and an edit is either changed on this date or was wrong from the start with a reason (PEN-17). (Amended by AM-16, Run 9.) | Must | CMP 4/4 stated; SME:AR, RT | DC1 |
| AST-02 | An **equipment tree**: an asset may have a parent asset (system, equipment, component). Every asset has a location; an asset's parent is optional | Must | CMP 3/4 (Fiix, MaintainX, Limble unlimited hierarchy); SME:AR | DC1 |
| AST-03 | Work orders roll up from component to equipment to system to location for reporting; asset history can be viewed at any level | Must | SME:MD, AR | none |
| AST-04 | Asset browser organized by location first, with search, filters and QR scan | Must | SME:RT | none |

## C2. Identity and data quality

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| AST-05 | Every asset has a **permanent system ID** and a **human tag** that can change; manufacturer, model and serial number are separate fields | Must | SME:AR, GH; RES 8 | DC3 |
| AST-06 | A **naming convention** can be set per asset class; the system warns on duplicates (same serial number; similar name in the same location and class) | Should | RES 6, 8; SME:AR | DC3 |
| AST-07 | Creating a generic catch-all asset is allowed only by an admin and is reported as a data-quality item | Should | RES 8; SME:AR | none |
| AST-08 | **CSV import** with a template, dry run, validation, duplicate detection and an error report; import of locations, assets, hierarchy and classes | Must | CMP 4/4 stated; RES 6, 8 | none |

## C3. Classes, criticality, flags

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| AST-09 | Every asset belongs to an **asset class**. A class defines default fields, checklists, PM sets, failure-mode lists and criticality. The product ships an empty class library; the licensee fills it | Must | CMP 2/4 (Fiix categories, Limble templates); SME:AR; RES 11 | DC4 |
| AST-10 | **Criticality** on a configurable scale (default A, B, C) with the consequence of failure written beside each level; drives priority, PM and spare-part stocking rules | Should | CMP 1/4 (Fiix); SME:AR | DC2 |
| AST-11 | A separate **safety-critical** flag, independent of criticality | Should | SME:WF | DC2 |
| AST-12 | Optional **pack flags** on an asset: process-critical equipment, life-safety equipment, food-contact equipment, lockout required, permit required, authorized-repair only. Protected like AST-11: AI and imports never change a pack flag (PR03 7.9, AST-08) | Should (**Must when the matching pack is switched on**, PEN-39) | REG 1910.119(j)(1), 482.41, 117.40, 1910.147, 1910.178(q)(1); SME:WF | Content by pack in Module F |
| AST-13 | **Refrigerant appliance record** (pack): refrigerant type, global warming potential, full charge, appliance category | Should | REG 82.157(c)(2), 84.106; SME:CL; REF-04, REF-05 | HVAC pack |
| AST-14 | **Vehicle record** (pack): company number, make, serial number, year, owner if not the carrier | Should | REG 396.3(b)(1); SME:TB; FLT-01 | Fleet pack |

## C4. Status, lifecycle, movement

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| AST-15 | Asset statuses: in service, out of service (reason required, WOM-47), standby, retired, disposed. Status history is kept **Mothballed** is a further status, with an interval and a source; it is not downtime and is distinct from standby and out of service (PEN-38). **Standby** carries a since-date so idle time can be reported (PEN-38). The retention anchor for an appliance record (a refrigerant appliance is its own asset, linked to a vehicle by the coupling link) is its own retire event, not the vehicle's disposal date (PEN-16, PK7). (Amended by AM-15, Run 9.) | Must | SME:WF, AR; WOM-47 | none |
| AST-16 | **Retire; never delete.** Retiring suspends PMs and keeps all records for their retention periods (WOM-49) | Must | SME:AR, WF; D10 | none |
| AST-17 | **Transfer** an asset between locations or sites with an approval step, reason and history, including rotating spares | Should | CMP 3/4 (Fiix, MaintainX, Limble); SME:MD | none |
| AST-18 | Install date, purchase date, purchase cost and replacement asset value; supplier. No depreciation or accounting in version one | Should | CMP 3/4 depreciation stated; SME:AR, MD, GH; SMRP metric uses replacement value (secondary) | DC5 |

## C5. Documents, parts, warranty, meters

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| AST-19 | Documents on the asset (manuals, drawings, photos, procedures) with revision history; viewable offline. Revision rules (PEN-35): revisions are immutable once approved; each has an approver, an effective date and a superseded state; one document can link to many assets and locations; a work order or procedure reference pins a revision and a later revision does not rewrite the pinned one. (Amended by AM-08, Run 9.) | Must | CMP 2/4 stated (Fiix profile, MaintainX attachments); SME:GH, WF | none |
| AST-20 | **Bill of materials** linking an asset or model to spare parts, shown on the work order | Should | CMP 2/4 (Fiix, Limble) | Needs Module D |
| AST-21 | **Warranty** records: provider, start, end, terms, documents; multiple per asset; alert before expiry | Should | CMP 3/4; SME:MD, AR | none |
| AST-22 | **Meters** on an asset with units, source and history (see PMS-20) | Must | CMP 4/4 | none |
| AST-23 | **Cost of ownership** per asset from labor, parts and other costs on its work orders | Should | CMP 4/4 stated in some form; SME:AR | none |

## C6. Labels, history, access, maps

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| AST-24 | Generate and print **QR and barcode labels** (sheet and label printer formats); scanning opens the asset on the phone, offline | Must | CMP 3/4; SME:RT | none |
| AST-25 | One **asset timeline** shows work orders, inspections, readings, downtime, parts used, status changes, documents and certifications | Must | CMP 4/4 (asset history); SME:all | none |
| AST-26 | Access by site and role; selected assets (for example safety systems) editable only by named roles | Should | SME:WF | Module H |
| AST-27 | Address and coordinates stored from day one; a map view of sites and assets | Could | CMP 1/4 (Limble geolocation); SME:MD | DC6 |
| AST-28 | Asset operating-status monitoring (online or offline) | Could (later) | CMP 1/4 (MaintainX) | with sensors, DB5 |
| AST-29 | **Downtime cost rate** per asset or class, entered by the customer per hour, used to value downtime in reports and shown labeled as the customer's figure | Should | Panel review 1; SME:RG, AR | none |
| AST-30 | **Check-in and check-out** for portable assets and tools, with who, when, expected return and condition | Could | CMP 1/4 (Limble Enterprise); competitive review CR-04; DEC DS3 | none |

## Decisions (working defaults from the SME personas; not yet ruled)

| # | Decision | Recommended |
|---|---|---|
| DC1 | One tree or two | Two linked trees; location required, parent asset optional |
| DC2 | Criticality | Configurable scale, default A, B, C with written consequences; separate safety-critical flag |
| DC3 | Asset ID and naming | Permanent system ID plus editable tag; naming convention per class; duplicate warning |
| DC4 | Class templates in Phase 1 | Yes; ship an empty class library |
| DC5 | Depreciation and finance | Values only; no accounting; depreciation later |
| DC6 | Map view | Could; store coordinates from day one |

## Counts
28 asset requirements (AST-01 to 28). Items with only SME or INF tags need a real practitioner's confirmation before they are built.
