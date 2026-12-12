---
id: SAF-15
title: "The pack ships structure, not procedures or standards text"
module: "Pack A Safety (SAF, Module F1)"
priority: Must
pack_tag: "Pack-1"
phase: run12
slice: "F1"
round: "R1"
status: Resolved
source: "F1 file row SAF-15 (F1-A); PMS-19; grounding G1 (SAF-15)"
tag: PARTIAL
decisions: ["Run 12 Addendum S1", "Run 12 Addendum S27", "F1 SFD4", "F1 DI6", "AIF-08", "Run 9 Addendum D30"]
owner-overlap: "SAF-14 (loader and schema), SAF-47 and SAF-50 (R2 permit skeletons), SAF-57 (R4 checklist skeleton), SAF-23 (AI limits)"
screens: []
components: []
---

# SAF-15 - The pack ships structure, not procedures or standards text

## Requirement

**The pack ships structure, not procedures.** The pack ships field layouts, empty procedure and permit templates, starter checklist skeletons marked "starter, review by your safety person", and the clocks and retention defaults from SAF-68. It ships **no energy control procedure text and no standards text**. Each licensee writes its own procedures.

Priority (F1 file): Must (Pack-1)

Source (F1 file): CORE PMS-19; DEC DI6, AIF-08; SME:WF

Open question (F1 file): none

## Grounding

Tag: PARTIAL. REUSE: the registry that carries field layouts, status lists, signature levels and empty templates as data; the "no shipped content" rule held by tests. NET-NEW: the "starter, review by your safety person" marker on skeletons and a structural guard against procedure or standards text in pack files.

- Structure carriers: record type `fields_schema`, `status_list`, `signature_level` (M089:18-24); validation `PackProblems` `Wrenchwell.Data/Setup/SystemSeeder.Packs.cs:60-100`; permit template version (M099:25); slot rules (M095).
- No content shipped: Run 9 Addendum D30; no `*.pack.json` in the repo; structural test "no seeded record type is a test_pack type or carries pack_code" `Tests.Integration/Run9/Run9RoundR2Tests.cs:302-308`.
- Thresholds as data, literal regulatory numbers refused by a structural test (PLT-37 note); values read through `IRuleValues` `Wrenchwell.Packs.Contracts/PackContracts.cs:11-31`.
- AI never drafts regulated text: `PackRecordSupport.EnsurePerson` `Modules.Retention/PackRecordSupport.cs:101-104`.
- Not found by: starter, "review by your safety", is_starter, skeleton (only unrelated matches `Closeout.cs:11`, `LocationEndpoints.cs:56`).

SAF findings:
- SAF-15a: F1 cites PMS-19 for starter skeletons; there is no starter flag in the repo, so the marker is new data (`starter: true` plus the exact label).
- SAF-15b: the folder loader did not register record types or retention, so "the pack ships field layouts" could not run through the product path until SAF-14 wires it.

## Design

- Manifest schema (SAF-14) refuses any key not in the schema, so a pack file cannot carry procedure documents, attachments or revision bodies: there is no key for them.
- `starter` marker: any template-like manifest item (`permit_templates`, `checklist_templates`, `record_layouts` sections that are skeletons) may carry `starter: true`; the validator then requires `starter_label` equal to "starter, review by your safety person" and the UI shows it as a chip until a licensee person records a review. The review gate for publishing a starter-marked permit template (R2) or checklist template (R4) uses this shared validator; R1 builds the validator and the chip.
- Tripwires on shipped (folder-loaded) files: any free-text string longer than 400 characters is refused; a string containing a CFR section pattern (`\b\d{2}\s*CFR\b` or `\b1910\.\d+`) is refused outside a field named `citation`; structural test `SafetyPackStructureOnlyTests` scans every `*.pack.json` in the repo for these, for empty arrays that should be empty (procedures: none) and for keys outside the schema. The notice (SAF-12) is the one place with sentences, capped at 400 characters per statement.
- Shipped Safety content in R1 (structure only): the `safety_energy_control` family file with record types `energy_control_procedure` and `energy_exception`, document kind `energy_control_procedure`, flag definitions, role templates, notice placeholder, notification types, qualification requirements. Exception condition labels c1..c8 ship as "Condition n (wording supplied by the licensee or counsel)" because the eight conditions are rule text.
- No new tables, routes or events beyond SAF-14's. RS: external content (what is shipped), audit.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: each licensee writes its own procedures; shipping rule text invites "the software said so".
- Imani Broussard [SME]: "AI never writes" must be testable; a pack file with no place for procedure text makes it structurally true.

## Acceptance

### SAF-15-AC1: shipped pack has structure and no procedure text (source acceptance)
- **Given** the repo's `safety_energy_control` pack file
- **When** `SafetyPackStructureOnlyTests` scans it
- **Then** it finds record layouts, an empty procedure library (zero documents), no string over 400 characters and no CFR pattern outside `citation`; the starter-marked items all carry the exact label "starter, review by your safety person"

### SAF-15-AC2: procedure text in a pack file is refused (negative)
- **Given** a pack file whose `record_layouts` field has `label` of 612 characters, and another with a key `procedures`
- **When** the loader or the structural scan runs
- **Then** the first is refused "record_layouts[0].fields[4].label is longer than 400 characters (a pack ships structure, not text)"; the second "key procedures is not a manifest key"; nothing is written

### SAF-15-AC3: starter marker needs the exact label
- **Given** a template item with `starter: true` and `starter_label` "starter"
- **When** the loader validates it
- **Then** it is refused "starter_label must read: starter, review by your safety person"; with the exact label it validates and the chip shows on the template list

### SAF-15-AC4: isolation and licensee text stays licensee's
- **Given** organization Alpha that wrote procedure "LOTO-PRESS-3" and organization Bravo with the pack on
- **When** Bravo lists procedures and opens Alpha's document id
- **Then** Bravo sees zero rows and a 404 with the unknown-id body; negative control NC1 (Alpha lists, sees LOTO-PRESS-3) and NC2 (Bravo creates its own, 201)

### SAF-15-AC5: audit of loading shipped structure
- **Given** the folder load of the shipped file at first start
- **When** it completes
- **Then** `platform.packcontent.loaded` is written once with the content hash and key list, and a second start with the same file writes nothing

## Deferred

- The review gate that blocks publishing a starter-marked permit template (R2) and checklist template (R4): built by those rounds on this round's validator.

## Resolution (Run 12 R1)

- Evidence (commits on feature/20261116-wrenchwell-run12): schema 4ec39949 (M113-M117), red tests by the QA Engineer subagent before the code 7eff7288 (R1b), 0fc6d563 (R1c), 51a0d8e8 (R1d), 035c8ec8 (R1f), 3b52f37b and d2afaa4d (R1g, R1h); code 6a675bf9 (R1b loader and notices), 9df0a2a2 (R1c guard, links, entries, lock, role templates), fcb3c16a (R1d procedures, M118), d850c5ec (R1e screens), 4b5a61ee (R1f layout views), 86a5a7b2 and the R1h fix (R1g, R1h); E2E 8ef8c6b7.
- Suites: backend unit 2381/2381; integration INT/Run12 191/191 plus siblings (records, signing, documents, qualifications, review tasks, permissions, packs, visibility) green; structural Run12 R1b-R1f and the guarded shards green; frontend 2135/2135; mobile 901 passed; E2E run12-r1 green on the Developer stack (counts in dev_status.md R1).
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
