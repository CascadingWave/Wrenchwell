---
id: REC-51
title: "Imported and legacy records stay unsigned; review by a new signature"
module: "Pack D Regulated electronic records (REC)"
priority: Should
phase: run15
slice: "F3"
round: "R4"
status: Resolved
source: "F3 file row REC-51; grounding G3 (REC-51); Addendum PD10, PD29"
tag: REUSE
decisions: ["PD10", "PD29", "PLT-22", "RC6 (meaning list, not a slot rule)"]
owner-overlap: "REC-08 (meaning list, R1), FDA-51 (outside records imported, R8)"
screens: ["work-orders/:id addendum signing (imported order)"]
components: ["signature meaning list value import_review (pack config_lists)", "work order addendum signature (built)", "import plan unknown-column warning (built)"]
---

# REC-51 - Imported and legacy records

## Requirement

Imported records are flagged as imported, marked unsigned, and excluded from KPIs by default (PLT-22). They cannot carry an imported signature image or name as if it were an electronic signature. A customer may sign an imported record with a new signature of meaning "review of imported record"; the time shown is the real signing time and the imported flag stays. Acceptance (F3): a CSV row with a signer name creates an unsigned record that shows the name as text only; a later review signature shows today's time. Priority: Should (Pack-1). Source: PLT-22; WOM-44; AST-08; S11 11.70; SME:WF.

## Grounding

Tag: REUSE (data). Re-read where marked; M043 per grounding.

- No import template targets pack records or signatures (template target list in `M255_RefrigerantImportedHistory.sql:26-34`, per grounding); unknown file columns are ignored with a warning (`Imports/ImportPlan.cs:106`).
- An imported work order is closed, `imported`, `kpi_excluded` and unsigned; the database refuses any signature or child except an addendum and the addendum's own signature (`M043_ListsImport.sql:162-166`, per grounding).
- A signature row can be created only by the signing services; imports run under source `import_batch`, refused by `RegulatedActorGuard` (`SharedKernel/RegulatedActorGuard.cs:23`).
- The addendum signature takes any active meaning from the signature meaning list (`Work/SignatureService.cs:643-654`). Not found: the meaning "review of imported record" in any seed or content. G3's "slot rule on the work order inspection type" is corrected: work order addenda have no slot rules (RC6).

## Design

- Data only: meaning `import_review`, label "Review of imported record", in the pack's `config_lists` (merged into R1's meaning list; the customer can retire it, never delete it). Signed time is the DB clock as built (K740, K761); the imported flag is untouched.
- A line in the pack notice states that pack records are created by people and have no import path in Pack D. No code.

## SME lens notes

AI persona lenses, not experts; no compliance sign-off. Workflow lens (WF): legacy history is read, not trusted; a reviewer signing "I reviewed this imported order" today is honest about when [SME].

## Acceptance

### REC-51-AC1: an imported order stays unsigned and the name is text only
- **Given** Lakeview Plant (Alpha, synthetic) and a CSV of work orders with columns including `signer` and `legacy_number` "LEG-0042"
- **When** the file is imported and Dana Ortiz opens the order
- **Then** the plan warns `Unknown column "signer" is ignored`, the order is `imported`, closed, `kpi_excluded` and unsigned, `LEG-0042` shows as text, and no signature row exists; a direct insert of a signature on the order as `ww_app` fails (WW001)

### REC-51-AC2: a review signature shows today's time; non-person and cross-org attempts refused (negative controls)
- **Given** the imported order, Dana with signing rights, an import batch and an API key, and Nadia Cole (Bravo administrator)
- **When** Dana signs the order's addendum with meaning "Review of imported record", the import batch and the API key try the same, a replay of Dana's call arrives, and Nadia tries the same on the Alpha order
- **Then** Dana's signature shows the real DB time and the meaning label snapshot while the order stays `imported`; the non-person calls are refused 403 with a refusal row and nothing stored; the replay answers the same signature; Nadia gets the unknown 404

## Resolution (Run 15 R4)
Resolved in the Run 15 R4 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R4 STOP IDLE); evidence: tests REC51_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
