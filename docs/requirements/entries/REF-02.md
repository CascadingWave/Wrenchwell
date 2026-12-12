---
id: REF-02
title: "Pack content is data (version, source, effective date, release gates, adopt)"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R1"
status: Resolved
source: "F5 file row REF-02 (PLT-37; PLT-36; S84 84.106(a)(2); SME:CL, PN); grounding G1 (REF-02); Run 14 Addendum RR4"
tag: PARTIAL
decisions: ["RR4", "RR7", "RR10", "FL14", "FL26", "S2", "S33"]
owner-overlap: "REF-01 (content pin at switch-on), REF-29 and REF-35 (clock template versions; running clocks keep their start-date version), REF-18 (calculation parameter sets, one owner per number), PLT-37 (signed import, installed mode)"
screens: ["Packs admin (Adopt newer content dialog, content versions with status)", "Refrigerant notice (versions in force)"]
components: ["hvac_refrigerant.pack.json (ruleSets, config_lists, pack_settings, asset_classes)", "PackManifestValidation (Parts 82 and 84 tripwire)", "PackContentAdoptService", "IPackSwitchObserver.OnContentAdoptedAsync", "GET /packs/{id}/content/adopt-preview", "POST /packs/{id}/content/adopt", "HvacPackStructureOnlyTests", "NoSourceNumbersInCode"]
---

# REF-02 - Pack content is data (version, source, effective date, release gates, adopt)

## Requirement

**Pack content is data.** Refrigerant types, GWP values, appliance categories, leak-rate thresholds, weight thresholds, clock lengths, caps, inspection intervals, leak-inspection and verification method lists, record field lists and checklist templates are content. Each item carries a **version, a source citation (for example "40 CFR 84.106(c)(2)(i)") and an effective date**, and updates without a code release. There is one content set per rule set (the 84.106 set and the 82.157 set). **No number from the sources is written in code.** Installed mode imports a signed content file (PLT-37). The product ships only values the sources collected here support; where a list was not collected (the GWP table of 84.64(b)), the customer enters the value and its source until content is loaded.

Priority (F5 file): Must (Pack-1)

Source (F5 file): PLT-37; PLT-36; S84 84.106(a)(2) (points to 84.64(b)); SME:CL, PN

Open question (F5 file): Who loads and approves the GWP list? (Q5)

Acceptance (F5 file): content v2 changes the comfort cooling threshold effective 1 July; a clock that started 1 June keeps v1 and shows v1; a code search for the threshold numbers finds none outside content and tests.

## Grounding

Tag: PARTIAL. REUSE: content versions, citation, effective date, rule sets with versions, content-status gate, signed import. NET-NEW: a home for numeric reference tables and an adopt-newer-version action.
- Metadata per file: `version, citation, effectiveFrom, effectiveTo, releasedOn, summary` plus `contentStatus` (`unverified|verified`), `unverifiedReason`, `gateRecord`, `strictCitations`, `starterLabel` (`Packs.Contracts/PackLoaderContracts.cs:55-64`; validation `PackManifestValidation.cs:108-122`: verified needs a `gateRecord`). The release gates are therefore built as a content flag; Q5 stays a process step: the file ships `unverified` with the reason.
- Numbers as data: key `ruleSets` writes `rules.rule_set` and `rules.rule_value` (`Rules/PackContentLoader.cs:219`); a set has version, `source_citation`, `effective_from/to`, status, `org_id` null for pack-owned (`M006...generated.sql:223-240`); value kinds number, text, bool, date, json with a per-value citation. Rule sets are read by effective date, NOT pinned to the switch-on version.
- Lists: `config_lists` carries codes and labels only, at least one value (`Config/PackConfigLists.cs:26-80`).
- Calculation parameters: `app.calc_parameter_set` (M084) has no manifest key; R2 adds `calculation_parameter_sets` (RR7). One owner per number: the advisory numbers of R1 live in `ruleSets`, the leak-rate thresholds in parameter sets.
- Signed import of a content file: ECDSA P-256, installed mode only (`PackLoaderContracts.cs:80-170`).
- Tripwire: `CfrPattern` and Fleet's `StandardsTextPattern` are applied to every string outside a `citation` (`PackManifestValidation.cs:37-47, 693-720`). A section number such as "84.106" without the word CFR passes today (F5-REF-02-3).
- Adopt: switch-on pins `content_version_id` (`PackSwitchService.cs:125`); materialized things (class `pack_config`, lists, attribute choices, tiles) read the pinned version and never move (`Data/PackContentPins.cs:13-24`, CSE-17). No action adopts a newer version without a switch-off, and switch-off is refused while a regulated clock is open (F5-REF-01-3, F5-REF-02-2).

F5-REF-02-1 (stale premise): thresholds, intervals and caps fit `ruleSets` and clock templates; no new content table. F5-REF-02-2 (real gap): the "v2 effective 1 July" acceptance works for rule sets read by date; for materialized content it needs the adopt action. F5-REF-02-3: the tripwire does not know Parts 82 and 84.

## Design

- One file `Wrenchwell.Packs.Content/hvac_refrigerant/hvac_refrigerant.pack.json` (one file per version: `uq_pack_content_version (pack_id, version)`), version 1.0.1 in R1, `contentStatus: unverified` with reason, `strictCitations: true`, `starterLabel`. The two rule sets are `ruleSets` item groups named `refrigerant.rule.84_106.<topic>` and `refrigerant.rule.82_157.<topic>` (underscore in the number, so the tripwire does not fire), each with its own version, citation and effective date. R1 values: weight thresholds, GWP threshold and basis, applicability date, full charge determination date; `refrigerant.common.reference` carries `gwp_by_type` and `type_classes` as empty json (not collected). The full content parameters list of rounds R2 to R6 is in spec 5.2.
- Tripwire (additive, no pack branch): `\b8[24]\.\d{3}` outside a property named `citation`, on every folder pack file; message "carries a Part 82 or 84 section reference outside a citation". Numeric values are JSON numbers, never strings. Structural tests `HvacPackStructureOnlyTests` and `NoSourceNumbersInCode` (spec 5.3).
- Adopt (additive): `GET /packs/{id}/content/adopt-preview?siteId&toVersionId` returns items by key (added, changed, removed), notices to confirm, what this build applies, what it does not apply yet, the open regulated clocks with their kept template version and due date, and a `previewHash` over all of it. `POST /packs/{id}/content/adopt` `{scope, siteId?, toVersionId, previewHash, reason, noticeConfirmations?}`: person only, `configuration.edit` as the switch; under the same advisory lock as the switch the hash is recomputed (stale gives 409 `preview_stale`); the open pack_switch row is closed and a new row pinned to the new version is added; `IPackSwitchObserver.OnContentAdoptedAsync` runs (class `pack_config`, `pack_id`, list values added, choices appended, reporting registered); clock templates, PMs and review templates are listed as "not yet applied" until R3 adds the publish-version path. A running clock keeps its template version and due date (the adopt never touches `work_order_clock`).
- Audit: `config.pack_content.adopted` (same transaction), `config.pack_content.adopt_refused` (own unit); reused `assets.assetclass.pack_config_updated`, `platform.packcontent.loaded` and `.refused`. Retention: pack content is platform data.
- Content status chip: the existing admin chip reads `GET /packs/content` (`features/config/packs.ts:45-55`).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Priya Nair [SME]: a content file with a bad signature is rejected and logged, and running clocks are untouched; moving an organization to a newer version must be an explicit, recorded act, never a side effect of a deploy [INF].
- Colette Landry [SME]: the GWP list must come from a person who answers for it; until then the customer enters the value and where it came from [INF].

## Acceptance

### REF-02-AC1: content v2 changes a threshold by effective date (source acceptance, advisory number)
- **Given** content 1.0.1 with rule set `refrigerant.rule.84_106.applicability` `weight_threshold_lb` 15 and a test content 1.0.2 whose rule set version 2 sets 20 effective 2027-07-01; an appliance with a full charge of 18 lb
- **When** a reader asks `GET /refrigerant/appliances/{id}/advisory?on=2027-06-15` and `?on=2027-07-05`
- **Then** the first answers the weight check as pass against 15 (version 1, effective date and citation shown) and the second as fail against 20 (version 2); neither answer says "applies"

### REF-02-AC2: a running clock keeps its version through an adopt
- **Given** Alpha pinned to 1.0.1, an open provisional clock started 2027-06-01 (due date D, template version V1), content 1.0.2 effective 2027-06-20 that adds a protected field to the class `pack_config` and one list value, and Ines Okafor with `configuration.edit` at all sites
- **When** she calls the adopt preview, then `POST /packs/{id}/content/adopt` with the returned hash and the reason "Adopt June content"
- **Then** the preview lists the clock with its kept version and due date D; the adopt closes the old switch row and adds a row pinned to 1.0.2, updates the class (`assets.assetclass.pack_config_updated`) and adds the list value, writes one `config.pack_content.adopted` row naming from, to, reason and the clock; the clock row is byte-for-byte unchanged (same template version, same due date D)

### REF-02-AC3: standards text is refused outside a citation (tripwire)
- **Given** a planted pack file whose notice statement reads "Repair within 30 days under 84.106(d)" and a second planted file with the same reference only in the `citation` property and a threshold written as the JSON number 15
- **When** the loader validates both
- **Then** the first is refused with the file, the path and "carries a Part 82 or 84 section reference outside a citation" and writes `platform.packcontent.refused`; the second loads; a numeric string "82.157" in any value is refused with the same message; the shipped Safety and Fleet files still load

### REF-02-AC4: no source number in code; unverified until the gate (negative)
- **Given** the C# of the Refrigerant module, the advisory, completeness, retrofit and adopt services, and the shipped file
- **When** the structural tests scan them
- **Then** no numeric token among 15, 20, 30, 50, 53, 120, 125, 180, 270, 365 appears outside comments and strings in the C# (a planted file proves the scan fails), the file's `contentStatus` is `unverified` with a reason, a `verified` file without a `gateRecord` is refused, and `GET /packs/content` returns the status and reason for the admin chip

### REF-02-AC5: adopt guards, isolation and replay
- **Given** the pack on at Plant 1 and Plant 2, Lena Hart (administrator of Plant 2 only), a Technician, a Bravo administrator, and content 1.0.2
- **When** Lena calls the organization-scope adopt, the Technician calls the preview, the Bravo administrator calls the preview for Alpha's site id, a service-account (API key) caller posts an adopt, Ines posts an adopt with an edited hash, Ines adopts to 1.0.1 (the version already pinned), and finally Ines adopts correctly and resends it five times with the same operation id and then once with a new one
- **Then** Lena 403 (no write), the Technician 403, Bravo 404, the API key 403 `regulated_action_person_only` with `config.pack_content.adopt_refused`, the edited hash 409 `preview_stale` with the refusal row, the old version 422 `version_not_newer`, the correct adopt 200 once, the five resends 200 with no second row, the new operation id 409 `already_on_version`; negative controls NC1 (Ines previews, 200) and NC2 (a Bravo administrator previews Bravo's own pack state, 200)

### REF-02-AC6: concurrency and rollback
- **Given** two administrators holding the same valid preview hash
- **When** both adopt at the same time, and in a second run the audit writer fails during the adopt
- **Then** exactly one adopt succeeds, the other is 409 `already_on_version` or `preview_stale`, one `config.pack_content.adopted` row exists; with the failing audit writer nothing changes (the switch row, the class and the lists are as before)

## Deferred

The calculation parameter sets and the manifest key `calculation_parameter_sets` are R2; the publish-version path for clock templates, PMs and review templates (so an adopt moves them) is R3 (REF-35); the side-by-side old and new due dates for every clock kind are filled by R3. The release-gate process for the GWP list and the type list is an owed human check (Q5).
