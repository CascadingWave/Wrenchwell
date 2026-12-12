---
id: FDA-03
title: "Content change approval (diff of old and new values)"
module: "Pack D Food (FDA)"
priority: Should
phase: run15
slice: "F2"
round: "R5"
status: Resolved
source: "F2 file row FDA-03 (F2.1); grounding G4 (FDA-03); Addendum PD25"
tag: PARTIAL
decisions: ["PD25", "PD1", "RR2 (person-only, refusal with audit)", "PLT-37"]
owner-overlap: "FDA-02 (versions), FDA-04 (wording), R6 to R8 (later Food versions that use the diff)"
screens: ["settings/packs/:id/adopt"]
components: ["PackContentAdoptService (AppliedKeys, BuildAsync)", "PackAdoptKeyDiff ChangedDetail", "checklist template provisioner OnContentAdoptedAsync"]
---

# FDA-03 - Content change approval

## Requirement

**Content change approval.** Before a new content version goes live, an admin sees what changed (a side-by-side of old and new values, citation and effective date) and approves it; the approval is audited. Content never changes a customer's own procedures, tolerances or frequencies. Acceptance (F2): a content import with no approval stays pending; approving it logs who, when and the diff. Priority: Should (Pack-1).

## Grounding

Tag: PARTIAL. REUSE: staging, preview, approve by a person, audit. NET-NEW (small): the values in the diff and the widened applied keys. Source: G4 FDA-03, re-verified.

- Adopt is person-only with an audited refusal, a reason, a `preview_hash` that must match under the pack lock (409 `preview_stale`), notices to confirm, audit `config.pack_content.adopted` (`Config/PackContentAdoptService.cs:42-123`).
- The preview lists item CODES only (`PackAdoptKeyDiff(Key, Added, Changed, Removed)`, `Config.Contracts/ConfigR14Contracts.cs:7`, built at `PackContentAdoptService.cs:143-165`); old and new values, citation and effective date are missing.
- `AppliedKeys` (:28) has 11 keys; `checklist_templates` and `flag_definitions` are not among them (P3).
- Content never overwrites a tenant's procedures: tenant PMs and templates are tenant rows the provisioners find by name and keep.

## Design

- Additive `ChangedDetail` on `PackAdoptKeyDiff`: per changed item the old and new value as JSON text, old and new citation, old and new effective date, read from the two pinned content texts already loaded; included in the preview hash.
- `AppliedKeys` gains `checklist_templates` and `flag_definitions`: additions are applied (new template provisioned by the new adopt hook, new flag inserted); a changed existing item is kept as it is and listed "kept as it is" with its diff (spec 3.4, deviation D3). Pack-neutral, no Food branch.
- Approval is the existing adopt by a person with a reason; rules, imports, API keys, sync and AI are refused with one audited row.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Planner lens (Marcus Delacroix persona): showing the old and new value beside the citation is what lets an administrator approve in a minute; a list of codes makes them open the file [SME]. Records lens (Walter Fontaine persona): the approval row must name who and when and carry the diff so a later question can be answered [SME].

## Acceptance

### FDA-03-AC1: the preview shows old and new values, citation and effective date
- **Given** Alpha on Food 1.0.0 and a staged 1.0.1 that changes the citation of notice `food_applicability` and the label of a flag
- **When** Priya Nair (administrator) opens the adopt preview
- **Then** each changed item lists its old and new value, old and new citation and old and new effective date, the preview hash covers them, and no value is shown as applied that is only kept

### FDA-03-AC2: approval is audited with the diff; a stale or missing hash is refused (negative)
- **Given** the preview of AC1
- **When** Priya adopts with no `previewHash`, then with a stale hash, then with the right hash and a reason
- **Then** the first answers 422, the second 409 `preview_stale`, the third succeeds, writes `config.pack_content.adopted` with who, when, from, to and the diff keys, and a rule, an API key, an import and an AI caller each get 403 with one `config.pack_content.adopt_refused` row

### FDA-03-AC3: a changed existing checklist is kept; an added one is provisioned; cross-org control
- **Given** Alpha has edited its own copy of `food.hygiene_design_review`, 1.0.1 changes that template and adds `food.new_prompt_list`; Nadia Cole (Bravo administrator)
- **When** Priya adopts 1.0.1, and Nadia previews and adopts for Alpha's scope
- **Then** Alpha's edited template is unchanged and reported "kept as it is" with its diff, the new template exists once, Nadia gets 404 with the same body and nothing changes, and a replay of the adopt answers `already_on_version` with no second row

## Resolution (Run 15 R5)
Resolved in the Run 15 R5 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R5 STOP IDLE); evidence: tests FDA03_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
