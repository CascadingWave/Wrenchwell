---
id: FDA-11
title: "Foreign-material accounting and the broken-part flag"
module: "Pack D Food (FDA)"
priority: Should
phase: run15
slice: "F2"
round: "R5"
status: Resolved
source: "F2 file row FDA-11 (F2.2); grounding G4 (FDA-11); Addendum PD22, PD28, PD23"
tag: PARTIAL
decisions: ["PD23", "PD28 (drafts only after the user confirms)", "PD22", "D5", "Q4 (count form is the licensee's)"]
owner-overlap: "FDA-14 (skip notice shared), FDA-41 (R7 corrective action draft), FDA-39 (R7 record type), FDA-09 (shares the template)"
screens: ["work-orders/:id (checklist step)", "assets/:id (record a broken or missing part)", "food (broken parts list)"]
components: ["template step Tools, fasteners and removed parts accounted for (signature)", "record type food_broken_part", "POST /food/broken-parts", "Food record hook and notice food_broken_part", "RegulatedActorGuard"]
---

# FDA-11 - Foreign-material accounting

## Requirement

**Foreign-material accounting.** On a food-contact or in-food-area asset, a work order that opens the equipment includes a customer-defined step "tools, fasteners and removed parts accounted for", signed by the performer. A broken or missing part (a damaged screen, blade, bolt or wear part) is a one-tap flag that creates a notification to the food safety role and offers a corrective action draft (FDA-41). Acceptance (F2): the flag stores the part, the asset, time and user, and the draft is created only after the user confirms. Priority: Should (Pack-1). Open question Q4: is a tool count realistic with gloves on.

## Grounding

Tag: PARTIAL. REUSE: a checklist step with a signature, pack record types, role notice. NET-NEW (small): signature and notify keys in pack template content, and the one-tap flag. Source: G4 FDA-11, re-verified.

- Step types include check and signature (`Work.Contracts/ChecklistContracts.cs:20-30`; the signature step is signed in the signature dialog, `WorkOrderStepService.cs:754`); the step `Meaning` is a free label (`ChecklistContracts.cs:209,244`). Pack content cannot name a signature step or notify roles today (`Work/PackChecklistTemplates.cs:163-169`).
- A skipped step notifies nobody (P12); the shared skip notice is built under FDA-07.
- Pack record types are data (PEN-13, Run 12 S5; field kinds `Packs.Contracts/PackManifestValidation.cs:21`: no part-reference kind, so the part is text). Occurred-at, late flag and actor are record-level (M215, `Retention/PackRecordService.cs:303-335`, per Healthcare R2 premises).
- The corrective action record is R7 (FDA-39); in R5 the draft is an offer only.

## Design

- ONE required, skippable step in `food.lubricant_and_removed_parts` (spec 3.5): type `signature`, meaning "accounted for", `notify_on_skip true`, `notify_roles [food_safety]`; the count form (tool in, tool out) is the licensee's.
- Record type `food_broken_part` (`regulated true`, person-only, addenda after close; statuses `open`, `closed`; deviation D5, RS): `asset_id` required with a Food flag live, `part` text 3 to 200, `kind` broken or missing, optional note, occurred-at, link to the work order.
- Facade `POST /api/v1/food/broken-parts` (`pack_records.create`, operation id; replay 200; pack off 404): creates through `IKeyedPackRecords`, the record hook sends `food_broken_part` to the food safety role in the same unit, audit `food.brokenpart.recorded`; the answer carries `offers [{corrective_action_draft, requires_confirm true, available}]` with `available` true only when R7's record type is installed; R5 creates no draft. A non-person actor is refused by `RegulatedActorGuard` with `food.brokenpart.refused` in its own transaction.
- Notice text: "broken or missing part recorded on asset X"; never that food was affected.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Floor lens (Rosalie Thibodeaux persona): the count must be one step and one tap, or the technician skips it with wet gloves [SME]. Food safety lens (Walter Fontaine persona): a missing bolt is the case that matters; the record states the part and the time and leaves the judgment to a named person [SME].

## Acceptance

### FDA-11-AC1: the broken-part flag stores part, asset, time, user and notifies; no draft exists
- **Given** Prairie Foods (organization Alpha, synthetic), asset Filler pump FP-12 flagged food-contact with an open work order WO-512, the food safety role holder Amara Okafor, and Dana Ortiz
- **When** Dana sends `POST /food/broken-parts` with part "Impeller bolt M8", kind `missing`, `clientRecordKey` "dana-0615-a"
- **Then** one record stores the part, FP-12, the occurred-at, the user, a link to WO-512, `food.brokenpart.recorded` is audited, Amara gets one in-app and email notice "broken or missing part recorded on asset FP-12", the answer offers a corrective action draft with `requires_confirm true`, and no corrective action record exists

### FDA-11-AC2: rules, import, sync, API key and AI cannot create it; a non-food asset is refused (negative)
- **Given** a rule, an import batch, a sync caller, an API key and an AI caller acting for Alpha, and an asset with no Food flag
- **When** each calls the route, and Dana posts for the unflagged asset
- **Then** each non-person call is refused (403 `regulated_action_person_only`) with `food.brokenpart.refused` in its own transaction naming the actor kind, Dana's call answers 422 (asset carries no Food flag), nothing is stored and nothing is noticed

### FDA-11-AC3: replay gives one record and one notice; isolation with a control
- **Given** the call of AC1 sent five times (two at the same instant) with one `clientRecordKey`, organization Bravo (Nadia Cole) and Ravi Menon scoped to Plant 2
- **When** the calls run and Nadia and Ravi read or post against FP-12
- **Then** exactly one record and one notice exist, Nadia and Ravi get 404 with the same body, no notice reaches Bravo, and control: Dana at Plant 1 reads the record, 200; a skipped "accounted for" step on a work order records its reason and notifies once (shared with FDA-07)

## Resolution (Run 15 R5)
Resolved in the Run 15 R5 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R5 STOP IDLE); evidence: tests FDA11_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
