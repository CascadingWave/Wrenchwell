---
id: REF-62
title: "Type match warning by appliance pressure class (class list empty until content is loaded)"
module: "Pack C Refrigerant (REF)"
priority: Should
phase: run14
slice: "F5"
round: "R6"
status: Resolved
source: "F5 file row REF-62 (S82 82.161(a)(1); PLT-18); grounding G5 (REF-62); Run 14 Addendum RR23"
tag: PARTIAL
decisions: ["RR23", "RR4", "FL26", "D6"]
owner-overlap: "REF-61 (any_of_group), REF-04 (appliance record, R1), REF-60 (stamp flag type_mismatch), REF-02/REF-29 (content versions and adopt, R1), Q19"
screens: ["Appliance detail pressure class panel (empty state)", "Assign dialog warnings", "Record form warning banner"]
components: ["flag_definitions family ref_pressure_class (additive key family)", "qualification_requirements rows (asset_flag, group)", "QualificationGate (group merge)", "PerformerQualificationStamper (type_mismatch)"]
---

# REF-62 - Type match warning by appliance pressure class (class list empty until content is loaded)

## Requirement

**Type match warning.** The warning also compares the person's type with the type the appliance needs (small appliances Type I; medium, high and very high pressure Type II; low pressure Type III; Universal for all). This needs an appliance pressure class field whose definitions are in S82 82.152, which was not read. After content is loaded from a read of 82.152, a Type I technician on a low-pressure chiller shows the warning.

Priority (F5 file): Should (Pack-2)

Source (F5 file): S82 82.161(a)(1); PLT-18

Open question (F5 file): S82 82.152 not read (Q19). Requirement mapping from asset class to qualification (CG16)

## Grounding

Tag: PARTIAL. Mechanism REUSE (an `asset_flag` requirement subject exists: `QualificationRequirements.cs:288-297`; flags by manifest `flag_definitions`, values on `AssetPackFlag` set by a person); the any-of key is REF-61 glue; the pressure class content is NOT shipped.

- Deviation from grounding: G5 proposed shipping four flags with an unverified marker and no definition text. The addendum (RR23) says the field and the warning ship and the class list stays EMPTY until content is loaded. This entry follows the addendum: zero pressure class flags in the shipped file.
- A Universal holder must satisfy Type I, II and III only through the any-of key (F5-REF-62-2).
- No definition of a pressure class, no mapping sentence and no Part 82 text is shipped; the Parts 82 and 84 tripwire (RR4) refuses any in a value.

Design:
- The field is a flag family `ref_pressure_class` (additive optional key `family` on `flag_definitions` items: at most one flag of a family per asset; 409 `flag_family_conflict`). The family is declared with no members.
- A later content version supplies the members and the rows together: flag `ref_pressure_<class>` with, for each, requirement rows (subject `asset_flag`, `any_of_group: "ref_pressure_<class>.any"`) naming the accepted types, each with a citation and `unverified`, adopted through the R1 content-adopt action (approved, logged).
- The check applies at assignment (REF-61 path: the work order's asset flags merge with the template requirement) and at stamping (flag `type_match` is `type_mismatch` when the performer holds an active certification but none in the asset's group; a performer with none at all gets `no_certification` instead).
- With the list empty, or an appliance with no pressure class flag, no type warning is produced (nothing to compare); the appliance panel says "Pressure classes not loaded. The type match check is off until content is loaded." REF-68 (R7) lists appliances with no pressure class once the list exists.

## Design

- No table, no migration; content and two small code items (the `family` key and the stamper rule).
- Events: reuse `assets.flag.set` (existing flag event) and `records.*.created`; no new event.
- Permissions: setting the flag is `assets.edit` as built (person-only for protected pack flags per Run 12); no new verb.
- RS isolation: flag values resolve under RLS; the adopt action is an existing platform route.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Technician lens: a warning that fires for every Universal holder is turned off in a week; the group rule is what keeps it believable [INF].
- Colette (compliance manager lens): do not ship a half-read list of classes; an empty field that says so is better than a wrong one [INF].

## Acceptance

### REF-62-AC1: the shipped pack has the field and no classes (addendum behaviour)
- **Given** the shipped `hvac_refrigerant` content at its first version
- **When** the structural scan reads the file and an appliance RA-114 is opened
- **Then** family `ref_pressure_class` is declared with zero members, there are zero pressure class requirement rows, no definition text appears outside `citation`, an assignment of any technician to RA-114 work yields no type warning, and the appliance panel shows the "not loaded" message

### REF-62-AC2: after content is loaded, a Type I technician on a low-pressure chiller shows the warning (source acceptance)
- **Given** a test content version adding flag `ref_pressure_low` with a requirement group "Type III or Universal", RA-300 (a chiller) flagged `ref_pressure_low`, Lena Brandt (Type I active), Priya Raman (Universal) and Dana Whitfield (Type II)
- **When** a leak inspection for RA-300 is assigned to each
- **Then** Lena and Dana get a type warning naming "Type III, Universal", Priya gets none, and each assignment is still allowed with a reason

### REF-62-AC3: the stamp carries the mismatch
- **Given** the same content and Lena posting a transaction against RA-300 on 2027-07-09
- **When** the transaction is saved
- **Then** it is saved with flag `type_mismatch` and a `stampWarnings` entry, a Type III holder's transaction on RA-300 has no flag, and Marcus (no certification) gets `no_certification`, not `type_mismatch`

### REF-62-AC4: no class set means no comparison; one class per appliance
- **Given** RA-114 with no pressure class flag and RA-300 with `ref_pressure_low`
- **When** Lena is assigned to RA-114 work, and a user sets a second class flag `ref_pressure_small` on RA-300
- **Then** RA-114 shows no type warning, and the second flag is 409 `flag_family_conflict` with the first unchanged

### REF-62-AC5: content discipline, negative and cross-org
- **Given** a content version that puts a class definition sentence in an item value, a Bravo administrator, and Alpha's RA-300
- **When** the version is loaded, and the Bravo administrator sets a pressure class flag on RA-300's id
- **Then** the load is refused by the standards-text tripwire naming the file path, the flag set is 404 with the same body as an unknown id, and negative control NC1 (Alpha sets the flag, 200) and NC2 (Bravo flags its own appliance, 200)

## Deferred

The pressure class list itself and its type mapping (waits on a read of the Part 82 definitions, Q19, and a practitioner); the data-quality item for appliances with no class (REF-68, R7).

## Resolution note (2026-11-26, Run 14 R6 close)

Resolved but one part owed: the positive half of AC3 (a certified performer who holds none of a type group's types on an appliance carrying two pressure flags is flagged type_mismatch) cannot be shown until the pack ships a pressure class; the negative half and the empty-list behaviour are verified. Owed, not faked.
