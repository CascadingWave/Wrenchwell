---
id: REF-49
title: "Leak inspection record: certification statement, parts not inspected, method warning"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R5"
status: Resolved
source: "F5 file row REF-49 (S84 84.106(g)(2), (g)(3), (l)(5); S84 84.102; S82 82.157(g), (l)(3); WOM-48; WOM-51); grounding G4 (REF-49)"
tag: PARTIAL
decisions: ["RR18", "RR20", "RR23", "RR27", "Run 12 S22, S42", "Run 13 FL15"]
owner-overlap: "REF-48 (completes the PM), REF-51 (covered-by-ALD category), REF-60 stamp (R6), REF-61 warning at assignment (R6), REF-65 addenda only (R6), REF-73 permissions (R7)"
screens: ["Leak inspection form (refrigerant/inspections/new)"]
components: ["leak_inspection record type and layout", "warning_rules scope self (entries_all_in)", "config_lists ref_inspection_methods and ref_parts_not_inspected_categories", "completion_sources on the inspection PMs"]
---

# REF-49 - Leak inspection record: certification statement, parts not inspected, method warning

## Requirement

**Leak inspection record.** Fields per the source: date; method or methods; the location of each leak found; and a certification by the certified technician that all visible and accessible parts were inspected. Parts not inspected are listed with a category from content: insulated, under ice, underground, behind walls, otherwise inaccessible; personnel would be elevated more than two meters; unsafe, as determined by site personnel. A warning shows when only methods that do not find the location of a leak are chosen (standing pressure or vacuum decay, sight glass, receiver level, pressure check, charging chart). The technician is the person who signs; the customer's counsel decides whether the signature level is simple or Part 11 style (WOM-51, A9).

Priority (F5 file): Must (Pack-1)

Source (F5 file): S84 84.106(g)(2), (g)(3), (l)(5) [V]; S84 84.102 "Leak inspection" [V]; S82 82.157(g), (l)(3); WOM-48; WOM-51

Open question (F5 file): none

## Grounding

Tag: PARTIAL. Record type, signing and lock are built (Run 12); the self-scope warning and the technician's right to sign are small additions.

- Certification statement: `must_be_true` is checked at the final signature (`PackR6Values.MustBeTrue`, `PackRecordR12Support.cs:86-90`, SAF-62 pattern); `lock_on_signing` (`:23`).
- Parts not inspected: repeating rows are pack record entries (`PackRecordLinksEntries.cs:353`) with `required_when` (`PackRecordR12Support.cs:79-83`) and a config list for the category (`config_lists`, field kind `list`, S33).
- The only warning rule kind is `warning_rules scope same_asset` over other records (`PackRecordR12Support.cs:163`, `PackRecordService.cs:844-880`, S42); a field-value warning on the record itself does not exist. A `choice` field holds one value (`PackRecordSupport.cs:322-324`), so "method or methods" are entries.
- The technician baseline role holds no `pack_records` verb (`TenantProvisioning.cs:38,57,92`); HVAC technicians sign on a personal session at a customer's site.
- `inspection_date` as the performed date is refused in the future by `pm_performed_date_in_future` (`FleetR3SchedulingContracts.cs:34`), no extra work.

F5- findings (G4):
- F5-REF-49-1: the warning needs an additive layout rule `warning_rules` with `scope: self` (kind `entries_all_in`); generic, no refrigerant word in code.
- F5-REF-49-2: "technician certifies" meets REF-61 (check at signing, R6) and the baseline roles: a role template `refrigerant_technician` (R1, R7) grants the sign right per site; the layout names `slot_signers` because `restrict_to_templates` is not enforced at signing for the technician type (REF-57 adds the opt-in check for officials).
- F5-REF-49-3: the performed date drives the PM (REF-48).

## Design

- Content: record type `leak_inspection` (regulated, lock on signing, `signature_level simple` by default, Part 11 reachable by the type's dated level), layout of spec 2.4: occurrence and performed field `inspection_date`; `technician` user_ref with `user_ref_requires_verb refrigerant.create` and `slot_signers`; `certified_all_visible_accessible` `must_be_true`; entries `method` (at least one), `leak_found` (location, component), `part_not_inspected` (category, note); config lists `ref_inspection_methods` (each item carries `locates_leak`, citation) and `ref_parts_not_inspected_categories` (six source categories plus `covered_by_ald`, REF-51); `technician_cert_stamp` prefill source `performer_qualification` (R6; blank "not stamped" until R6, never an error).
- Warning: `warning_rules [{scope self, kind entries_all_in, entry_kind method, in_list_attribute locates_leak, value false, code methods_do_not_locate}]`; shown in the form and stored in the signed payload; never blocks.
- Completion: the PM definitions of REF-48 name `leak_inspection` in `completion_sources`; with no active schedule the record simply stands alone.
- Late entry: occurrence block (Run 13), late flag and reason when recorded after the margin.
- Audit: existing `records.packrecord.created`, `records.packentry.added`, `records.packsignature.signed`, `records.packrecord.locked`, `records.packrecord.addendum_added`, `scheduling.pmcycle.completed_by_record`; refusals `records.signature.refused`. No new event.
- Permissions: `refrigerant.create` to create; signing by the named technician only.
- Retention: R6 defaults (three years minimum).
- Migrations: none.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette Landry [SME]: a tech on a rooftop picks "sight glass" because it is what he looked at; the warning must say it does not find where a leak is and let him add the detector he also used, not scold him [INF].
- Walter Fontaine [SME]: the certification is the technician's statement; the product records that he made it, it does not make it true; no wording like "verified" [INF].
- Priya Nair [SME]: a technician signing on a customer's tablet must use a personal session; a shared session is refused by the existing identity rules [INF].

## Acceptance

### REF-49-AC1: cannot close without the certification statement (source acceptance)
- **Given** Alpha, appliance RC-204, Tanya Okafor holding `refrigerant.create` at Cold Store 2, a draft `leak_inspection` dated 2027-03-04 with method "electronic detector" and the certification box unticked
- **When** Tanya signs
- **Then** the response is 422 `must_be_true` for `certified_all_visible_accessible`, nothing is locked; after ticking, the signature succeeds, the record locks, and `records.packsignature.signed` is written

### REF-49-AC2: sight glass alone shows the warning (source acceptance)
- **Given** a draft with only the method "sight glass" (content flag `locates_leak` false)
- **When** the form is shown and then signed
- **Then** the warning `methods_do_not_locate` appears and is stored in the signed payload, the signature is allowed; adding "electronic detector" removes the warning

### REF-49-AC3: parts not inspected need a category from the list
- **Given** a draft listing a part "evaporator coil" with category "under ice" and another with category "too heavy"
- **When** Tanya signs
- **Then** the second is 422 (category not in list `ref_parts_not_inspected_categories`), the first is accepted; a part with category "covered by ALD" is checked by REF-51

### REF-49-AC4: future date refused and nothing half-saved
- **Given** a draft with `inspection_date` 2027-03-05 and an active schedule on RC-204
- **When** Tanya signs on 2027-03-04
- **Then** 422 `pm_performed_date_in_future`, the record stays draft, the PM cycle is unchanged, no completion event exists (single transaction)

### REF-49-AC5: locked record takes addenda only
- **Given** the signed inspection of AC1
- **When** Tanya edits the leak location, a coordinator tries to reopen it, and Tanya adds an addendum with reason "location mislabelled"
- **Then** the edit and reopen are 409 `record_locked`, the addendum is accepted and dated, the original text remains visible, `records.packrecord.addendum_added` is written

### REF-49-AC6: signer and isolation (negative)
- **Given** a draft naming user Pat Ruiz as technician where Pat holds no `refrigerant.create`, an AI source, and Bravo's administrator
- **When** the draft is saved, an AI source signs, and Bravo opens the record id
- **Then** the save is 422 `user_ref_requires_verb`, the AI attempt is 403 `regulated_action_person_only` with `records.regulatedaction.refused`, Bravo gets 404 with the same body as a missing id; NC1 (Tanya reads, 200), NC2 (Tanya signs a valid draft, 200)

### REF-49-AC7: replay and a late entry
- **Given** a valid draft dated 2027-03-04 and a coordinator recording it on 2027-03-14 past the late margin
- **When** Tanya sends the sign request five times
- **Then** one locked record and one `scheduling.pmcycle.completed_by_record` exist, replays are 409 `record_locked`, `late_entry` is true with the required reason, and the PM next due is computed from 2027-03-04

## Deferred

The certification stamp and the "no active certification" warning at assignment (REF-60, REF-61, R6); a Part 11 decision is counsel's and stays reachable through `signature_level`; photo evidence beyond the existing record attachments.
