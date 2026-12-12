---
id: FLT-09
title: "Pack rules are data, with release gates and an unverified marker"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R1"
status: Resolved
source: "F4 file row FLT-09 (F4-A); grounding G1 (FLT-09); CORE PLT-37"
tag: PARTIAL
decisions: ["FLD7", "Run 13 Addendum FL1", "Run 13 Addendum FL14", "Run 13 Addendum FL26", "Run 13 Addendum FL30", "PLT-37", "SAF-14 (Run 12 S1, S2, S8)"]
owner-overlap: "PLT-37 (pack content as data), SAF-14 (loader), FLT-08, FLT-10, FLT-28 and FLT-30 (hold stamp used in R2), FLT-22 (retention versions, R3)"
screens: ["Packs (existing admin screen, unverified chip)", "Pack content versions (existing admin screen)"]
components: ["PackManifestValidation", "PackLoader", "PackContentPins", "HoldService (version stamp)", "app.hold (content_version_id, clearance_rule_snapshot)"]
---

# FLT-09 - Pack rules are data, with release gates and an unverified marker

## Requirement

**Pack rules are data, with release gates.** Every pack template, checklist, interval, retention default and notice carries a version, a source citation (file and paragraph) and an effective date; a record keeps the version it was made under; an update never changes an open clock or open DVIR hold silently (PLT-37). **Release gates (process, not product features), all to be closed before the pack ships:** (1) read the current official text and amendments of 396.3, 396.9, 396.11 and 396.13 and record what changed; (2) read appendix A and load it as pack content; (3) read 49 CFR 390.32 before any claim that the DVIR is a valid electronic record. Pack content for these is marked "unverified" until the gate is closed. Extension point: PLT-37.

Priority (F4 file): Must (Pack-1)

Source (F4 file): CORE PLT-37; REG [V] amendment notes at the end of 396.3, 396.9, 396.11, 396.13; 396.11(a)(6) points to 390.32 (not collected); SME:TB, WF

Open question (F4 file): none (F4 questions 2 and 3 on amendments and 390.32 are for counsel, FL30)

## Grounding

Tag: PARTIAL. REUSE: versioned content with citation and effective dates, record pinned to its layout version, retention defaults versioned with a floor, the switch pins a content version, clocks keep their version. NET-NEW: the `content_status` marker, citation required for three more keys, and a version stamp on a hold.

- Content metadata `version, citation, effectiveFrom, effectiveTo, releasedOn, summary`: `Packs.Contracts/PackLoaderContracts.cs:55`, `PackManifestValidation.cs:96-102`; `platform.pack_content_version` (M002, `content jsonb` M089, `content_sha256` M114:94).
- Record keeps its layout: `app.pack_record.layout_version` (M114:17), stamped at create `Retention/PackRecordService.cs:121-122`.
- Switch pins a content version: `Wrenchwell.Data/PackContentPins.cs:13-24`; clocks keep their version and move only by the logged action `POST /clocks/instances/{id}/version-changes` (`ClockEndpoints.cs:51-52`).
- Citation required only for `CitedKeys` (notices, flag_definitions, record_layouts, document_kinds, qualification_requirements, notification_types, role_templates), `PackManifestValidation.cs:33,146-155`; `checklist_templates`, `pm_definitions`, `clock_templates` are not in it.
- Not found by `unverified`, `verification_status`, `release_gate`, `gate_closed` in Packs.Contracts, Packs.Content, Modules.Retention. `app.hold` has `pack_code` but no content version column (`M099_PermitsDocumentsHolds.sql:406-433`).

F4- findings:
- F4-FLT-09-1: "every checklist, interval, clock carries a citation" is not enforced at load for `checklist_templates`, `pm_definitions` and `clock_templates`. R1 adds them to a per-pack strict list (header key `strict_citations: true`, set by the Fleet file) so Safety files are not retroactively refused.
- F4-FLT-09-2: "an update never changes an open DVIR hold silently": a hold has no version stamp and its clearance rule is read live by reason code (`Holds.cs:13-19`), so there was nothing stable to keep. R1 stamps the version and copies the clearance rule at placement.
- F4-FLT-09-3: the release gates are process; no code can verify that a person read a regulation. They are recorded as owed human checks (FL26).
- F4-FLT-09-4: the starter label is the Safety wording (see FLT-10-AC4).

## Design

- Content status: optional header keys `content_status` (`unverified` or `verified`; default `unverified` for the Fleet file) and `unverified_reason` (3 to 500 characters, names the gate: "release gate 1: amendments to 396.3, 396.9, 396.11, 396.13 not yet read" is written without paragraph numbers in the free text, with the numbers in `citation`), kept inside `platform.pack_content_version.content jsonb` (no column). Item-level `content_status` allowed on `notices`, `checklist_templates`, `pm_definitions`, `clock_templates`, `record_layouts`. A file that says `verified` needs `gate_record` (text naming the closing record, 3 to 200 characters) or the load is refused with file and JSON path. The marker is never a switch blocker: the pack ships as 1.0.x with the markers (FL26).
- Strict citations: header `strict_citations: true` makes `citation` required (text, "none stated" allowed) on `checklist_templates`, `pm_definitions`, `clock_templates`, `config_lists`, `asset_classes` items too. Validator change in `Packs.Contracts`, no Fleet branch.
- Display: "Unverified" chip on the Packs admin screen and the switch dialog, on the Pack content versions screen and in the Fleet screen header; no string anywhere says compliant, complete or certified; it says "valid through" and "held" where those are meant.
- Hold stamp: additive columns `app.hold.content_version_id uuid null` (FK `platform.pack_content_version`) and `app.hold.clearance_rule_snapshot jsonb null`. `HoldService.PlaceAsync` stamps the content version pinned for the site's switch (`PackContentPins`) and copies the `status_clearance_rule` in force at that moment; `ClearAsync` evaluates the snapshot when present. Holds placed before the migration have null and keep today's live read.
- Clocks: instances keep their template version already; R1 adds only the test. Layouts: record keeps `layout_version` (as built).
- Audit: `platform.packcontent.loaded` and `platform.packcontent.refused` (existing, payload gains `content_status`); hold placed event (existing) payload gains `content_version_id`. Retention: none new. RS: audit; retention (a content update never changes a stamped hold or a retention policy version already stamped, floor never lowered, FL6).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: "unverified" must be visible where a person relies on the text, not only in the admin screen; and nothing in the product may say the content is checked [INF].
- Priya Nair [SME]: a hold that re-reads its rule live changes meaning when content is updated; stamping at placement is the correct audit position [INF].

## Acceptance

### FLT-09-AC1: every item carries version, citation and effective date; a missing citation is refused (source acceptance, negative path)
- **Given** the Fleet file `fleet.pack.json` version 1.0.1 with `strict_citations: true`, one notice, three checklist templates and role templates
- **When** `Wrenchwell.Tools load-packs` loads it, and then a copy whose first checklist template has no `citation` is loaded
- **Then** the first load writes `platform.pack_content_version` 1.0.1 and every item reports version 1.0.1, a citation (or "none stated") and `effective_from` 2027-01-15; the copy is refused with the message `content.checklist_templates[0].citation is required` and `platform.packcontent.refused` is written; nothing is stored for the copy

### FLT-09-AC2: a record keeps the version it was made under
- **Given** a Fleet test layout `layout_version` 1 in force and a pack record made on 2027-02-03, then content 1.0.2 loaded with layout version 2 effective 2027-03-01
- **When** a second record is made on 2027-03-05 and the first record is read
- **Then** the first record still shows `layout_version` 1 and its original fields, the second shows 2, and the loader wrote `records.recordtype.layout_added` once

### FLT-09-AC3: an open hold keeps its version and its clearance rule
- **Given** an active hold on vehicle T-101 placed 2027-05-02 under content 1.0.1, its `content_version_id` and `clearance_rule_snapshot` set (outcome required: certification), and content 1.0.2 loaded on 2027-05-04 that changes the clearance rule
- **When** the hold is read on 2027-05-05, and a second hold is placed on vehicle T-102 on 2027-05-06
- **Then** the first hold still names 1.0.1 and its snapshot is unchanged and decides its clearance, the second hold names 1.0.2, and no audit row says the first hold changed; an open clock instance of the same vehicle keeps its template version (checked in the same test)

### FLT-09-AC4: unverified marker and its closure
- **Given** the Fleet file with `content_status: unverified` and `unverified_reason` "release gates 1 to 3 open"
- **When** Dana opens Packs and switches the pack on, and later a file 1.0.3 says `content_status: verified` once without and once with `gate_record` "OHC-F4-1 closed 2027-04-10 by counsel review"
- **Then** the "Unverified" chip shows on Packs, the switch dialog and the Fleet header, and the switch is not blocked; the `verified` file without `gate_record` is refused; with it, it loads, the chip disappears from the in-force version, and `platform.packcontent.loaded` carries `content_status = verified`

### FLT-09-AC5: isolation with negative control
- **Given** Alpha's hold on T-101 with `content_version_id` set and a user of organization Bravo, and a user of Alpha who holds `assets.view` only at Depot South while T-101 is at Depot North
- **When** each calls `GET /holds/{id}` and `GET /assets/{T-101}/holdStatus`
- **Then** both get 404 with the same body and no hold row; `pack_content_version` rows (platform data) are listed to both by `GET /packs/content` without any tenant data; negative control NC1 (an Alpha user at Depot North reads the hold, 200) and NC2 (Alpha places a hold, 200)

### FLT-09-AC6: idempotent load and no in-place change
- **Given** content 1.0.1 already loaded
- **When** the same file is loaded again, then a file with version 1.0.1 and one changed word
- **Then** the first is a no-op; the second is refused `pack_content_changed_in_place`, `platform.packcontent.refused` is written in its own transaction, and the stored hash is unchanged

## Deferred

The three release gates are process: owed human checks recorded in the rulings register (FL26, FL30), owned by Scott and counsel; they do not block the build. The hold stamp is built here; R2 (FLT-28 to FLT-30) uses it for DVIR holds.
