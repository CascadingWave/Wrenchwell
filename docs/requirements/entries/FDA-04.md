---
id: FDA-04
title: "No compliance claims (banned words and Part 117 tripwire)"
module: "Pack D Food (FDA)"
priority: Must
phase: run15
slice: "F2"
round: "R5"
status: Resolved
source: "F2 file row FDA-04 (F2.1); grounding G4 (FDA-04); Addendum PD24"
tag: PARTIAL
decisions: ["PD24", "HR27 (Run 13b closed word list, no negation exception)", "PMS-19 (no standards text shipped)", "stack rule: no legal sign-off"]
owner-overlap: "FDA-01 (notice wording), FDA-02 (structure test), every later Food entry that adds strings (R6 to R8 extend the scan)"
screens: ["all Food screens, reports, exports and notices (string scan)"]
components: ["PackManifestValidation Part117Pattern", "FoodPackStructureOnlyTests", "tests/Wrenchwell.Tests.Structural/Food/banned-words.json"]
---

# FDA-04 - No compliance claims

## Requirement

**No compliance claims.** No screen, report, export or notification produced by the pack uses wording such as "compliant", "audit ready" or "meets Part 117". Status words describe the record only (for example "calibration overdue", "review pending"). Acceptance (F2): a review of all pack strings and report titles finds no such claim; a test fails the build if a banned-words list matches. The product does not ship the customer's procedures or the regulation text; it ships citations and field structure. Priority: Must (Pack-1). Open question: the banned-words list is owned by counsel review.

## Grounding

Tag: PARTIAL. REUSE: the tripwire and the per-pack scan tests. NET-NEW (small): Part 117 patterns and a Food scan. Source: G4 FDA-04, re-verified.

- Loader tripwire: CFR pattern `\b\d{2}\s*CFR\b|\b1910\.\d+` and a Part 482 pattern refuse a match outside a `citation` property (`Packs.Contracts/PackManifestValidation.cs:44,60,979-982`). A bare "117.40(f)" in a label is not matched today.
- Scan test models: `HealthcarePackStructureOnlyTests` (header re-read: closed claim words, no negation exception, planted controls) and `Run13bRoundR3Tests.cs:283-345` (per grounding, not re-read).
- No product surface says "audit ready" or "meets Part 117" today (grep per grounding, not re-read); packets are named "audit packet".

## Design

- `Part117Pattern` `(?<![\d.$])117\.\d+` beside `Part482Pattern`, outside `citation` only; other packs' files must not match.
- `FoodPackStructureOnlyTests` scans `food.pack.json` outside `citation`, `Wrenchwell.Modules.Food*` string literals, `features/food`, `core/strings/food.ts`, report titles, tile labels, notification texts and report column labels, against ONE data file `banned-words.json` owned by counsel review: closed forbidden words `audit ready`, `audit-ready`, `compliant`, `complies`, `meets part 117`, `certified` (PD24), plus `compliance status` and `approved for food safety`. Whole words, case-insensitive, no negation exception. Allowed status words: "calibration overdue", "review pending", "not recorded", "not evaluated".
- R6 to R8 add their surfaces to the same scan; no word list lives in code.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Records lens (Walter Fontaine persona): "is not compliant" is still a verdict; the product must say nothing of the kind, so negation gets no exception [SME]. Counsel owns the list; the persona only keeps it in one editable place [SME].

## Acceptance

### FDA-04-AC1: the shipped surfaces pass and a planted claim fails
- **Given** the shipped Food content and sources, and planted copies with "audit ready" in a report title, "compliant" in a tile label, "certified" in a notification text and "meets Part 117" in a string literal
- **When** the structure scan runs on each
- **Then** the shipped surfaces pass, each planted copy fails naming the file and the word, and the same words inside a `citation` property pass

### FDA-04-AC2: no negation exception (negative)
- **Given** a planted notice statement "The pack is not compliant with anything" and another "The pack records and does not certify"
- **When** the scan runs
- **Then** the first fails, the second passes (the word "certify" is not on the list), and the list is read from `banned-words.json`, not from code

### FDA-04-AC3: Part 117 section outside a citation is refused at load
- **Given** a Food file whose label says "see 117.40(f)" and another whose `citation` says "21 CFR 117.40(f)"
- **When** the loader validates both, and the Safety, Fleet, HVAC and Healthcare files are validated
- **Then** the first is refused with the path of the label, the second loads, and none of the four other packs' files matches the new pattern; a price "$117.50" and a version "1.117.2" do not match

### FDA-04-AC4: surfaces added by a notification type and a report column are covered
- **Given** a planted report column label "Audit-ready flag" and a planted notification type text "Meets Part 117"
- **When** the scan runs
- **Then** both fail, the scan walks every Food report definition title, column label and notification text, and the shipped ones pass

## Resolution (Run 15 R5)
Resolved in the Run 15 R5 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R5 STOP IDLE); evidence: tests FDA04_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
