# Wrenchwell Run 14 - Release section for Pack C (HVAC and refrigerant)

Status: written at Gate 4 for Run 14. Structure and status only. It holds no standards text and no numbers from the regulatory sources. Nothing here states that a default, a notice wording or a test vector has been checked by a person: every such check is owed (part 5). Authors: AI personas are lenses, not experts; there is no legal or compliance sign-off in this document.

## 1. Scope

Rows in scope: 69 (REF-01 to REF-73 less the four deferred Could rows). Must 47, Should 22. Acceptance scenarios in the 69 REF entries: 457. Final-round entries FX14-1 to FX14-13: 13 entries (Must 3, Should 5, Could 5) with 59 acceptance scenarios.

Deferred Could rows (not built, no entry file): REF-17, REF-22, REF-27, REF-28. Owner: orchestrator. Default meanwhile: the capability is absent and nothing in the pack depends on it.

Per-round summary (rows built per round):

| Round | Rows | Count |
|---|---|---|
| R1 pack switch and appliance | REF-01 to REF-10 | 10 |
| R2 transactions, cylinders, leak arithmetic | REF-11 to REF-16, REF-18 to REF-21 | 10 |
| R3 results, restatement, clocks | REF-23 to REF-26, REF-29 to REF-35 | 11 |
| R4 exceedance, repair, verification | REF-36 to REF-47 | 12 |
| R5 inspections, ALD, plans, EPA packages | REF-48 to REF-58 | 11 |
| R6 certification, retention, packet | REF-59 to REF-66 | 8 |
| R7 reports, imports, guards, field | REF-67 to REF-73 | 7 |

R1 to R6 are Resolved with release rows. R7 rows and the FX14 final-round entries are as landed at Gate 4; their status lives only in the requirements folder.

Migrations on disk for Run 14, in order: M223_RefrigerantPermissionVerb, M224_RefrigerantAssetClassPackId, M225_RefrigerantProvisionalClock, M226_RefrigerantTransaction, M227_RefrigerantTransactionServiceColumns, M228_RefrigerantTransactionAddendum, M229_RefrigerantCylinder, M230_RefrigerantCylinderEvent, M231_RefrigerantTransactionCylinderLink, M232_ClockTemplateVersionR3Glue, M233_CalcSelftestRun, M234_RefrigerantRestatement, M236_PackRecordSourceRef, M237_WorkOrderClockR4Glue, M238_ClockTemplateVersionVariantCap, M239_ClockExtensionRecorded, M240_ClockCorrectionKinds, M241_WorkOrderPackItemCodes, M242_RestoreDateRead, M243_AssetDisposalDecisionRetire, M244_ReviewTaskSubjectIndex, M245_RefrigerantReleaseScheduleVerb, M246_QualificationStatusSuspended, M247_QualificationTypePersonOnly, M248_QualificationStatusHistory, M249_QualificationStatusHistoryBackfill, M250_QualificationRequirementAnyOfGroup. M235 is not on disk (the number was not used).

R7 migrations as landed at Gate 4. The entries name M280, M281 and conditional M282 and M283 as proposed numbers; the build takes the next free numbers (planned from M251 upward). No migration for K5 (already M222). All migrations are additive.

Carried and deliberately deferred (not built this run, disclosed): FX14-9 (K1, the release route for an out-of-service episode after an order's vehicle correction: a ruling owed to the Orchestrator) and FX14-10 (K11, no PM work order for the one due colliding with the frozen cycle key: deferred and disclosed). Both entries stay Open.

## 2. Premises corrected by grounding, and deviations

Corrected premises: the F5 core gaps CG1 to CG19 were mostly already built on main; PLT-18 was built; CG14 was built. Rows were scoped from disk, not from the F5 tags.

Disclosed deviations:

- No PDF output for EPA data packages (RR21): readable HTML in a ZIP plus JSON and CSV.
- The approval queue in the F5 acceptance text is replaced by refusal of non-person actors (RR2).
- An exceedance found only by a recompute is a task for a person, never an auto-created record (RR11).
- The inspection schedule keeps running while an appliance is mothballed (RR18), pending Q8.
- `ald_alert` is non-regulated so an import can create it; the clock it starts is regulated (RR19).
- REF-41 AC3 keeps the existing 409 closeout refusal (F1408); entry text amended with a dated note.
- REF-35 AC6: a second version-change proposal while the first waits is refused 409 (F1400).

## 3. Rulings for Owner

Each line: the ruling, the conservative default in force, and the reversal cost (a Developer estimate, not a measurement).

| Id | Ruling and default in force | Reversal cost |
|---|---|---|
| RR2 | Protected appliance attributes are person-only; others refused and audited; no approval queue | Medium: new queue, review task kind and screens |
| RR4 | Content adopt action moves an org to newer content with a preview hash; one person suffices | Low: add a second approver step |
| RR5 | Transactions and cylinders live in pack-own append-only tables, not the stock table | High: data move and report rewrite |
| RR11 | Recompute-found exceedances are tasks for a person | Medium: an auto-create path plus its audit |
| RR18 | Inspection schedule keeps running while mothballed | Low: a clock rule parameter, but data already stamped stays |
| RR19 | `ald_alert` non-regulated; alternative is person-only alert | Low to medium: flag change and import tests |
| RR21 | No PDF; HTML in ZIP plus JSON and CSV | High: a PDF engine is a new dependency |
| RR26 | Imported history goes to staging; acceptance person-only and triggers recompute | Medium |
| RR27 | New `refrigerant` permission area; accept_history and release_schedule verbs; technician baseline gets view and create | Low: role grants |
| F1405 | Restore-date read function reads session or installation scope only (M242) | Low |
| F1410 | The shipped coordinator role has no reports.view, so the R4 compliance report is not visible to it by default | Low: one role grant |
| F1417 | An addendum moving circuit_unusable_date earlier is refused for the retention anchor (anchor only moves later) | Low: relax the guard; stamped anchors would need a person decision |
| F1431 | The official role cannot delegate approval | Low |
| F1438 | An earlier circuit_unusable_date correction does not move the retention anchor | Low, same as F1417 |
| F1451 | No shipped role grants release_schedule | Low: role grant |
| F1453 | The appliance packet keeps the stricter established export rule (all sites) instead of "at the site" | Low |
| F1455 | Following record types keep their parent's retention | Medium: per-type policies |
| F1458 | An org retention period changes only the length; the shipped anchor, floor and basis stay | Low to medium |
| F1462 | Retention inherited only for class-filtered or attribute-anchored shipped policies, floors only from packs switched on for the org | Low |
| F1463 | Visibility is checked first for every actor (no existence oracle) | Low |
| F1411 | An official run under an undetermined rule set is superseded once a person chooses the set | Medium: calculation integrity rule |
| F1434 | A release with an addition in the window whose result is missing or unknown refuses | Low |
| F1446 | A calc_clear_window precondition without an open chain refuses the signature (fail closed) | Low |
| F1454 | A refused reopen of a regulated sealed record writes one audited refusal row per attempt | Low |

Other disclosed Developer decisions without a ruling needed (F1402, F1406, F1412, F1416, F1443, F1452, F1459 to F1464) are recorded in the run status file and the code comments. R7 rulings added at Gate 4 are listed with their ids in the Gate 4 report.

## 4. Content release gates

- Every default, notice wording, numeric parameter and starter label in the pack content is unverified until counsel and a practitioner review each. Owner: compliance manager. Default meanwhile: the content ships labelled draft.
- The content tripwire scan (patterns for the two federal parts) and the "citation required for numbers" scan run in the structural suite; zero matches outside quoted row ids and question numbers.
- The pack ships structure, not standards text. Parameter sets stay DRAFT until a person approves them; the official run uses only approved parameters.
- The self-test set is labelled draft (RR10).

## 5. Owed human checks

None blocks the build. Each is owed, with an owner and the default used meanwhile.

### Carried from Run 13 (FX14-11)

| Item | Owner | Status | Default meanwhile |
|---|---|---|---|
| Counsel and practitioner review of the Run 13 Fleet defaults and notice wording | counsel, practitioner | owed | Fleet defaults stay labelled draft |
| Real-device offline behaviour for Fleet | technician with a device | owed | Server-side offline flags only |
| One-minute packet time on real data | orchestrator | owed | The packet runs as built; time is unmeasured |
| Claude auth expiry window 2026-11-28 to 2026-12-01 (a build environment risk, not a product item) | orchestrator | owed | Sessions started in the window need a re-login |

### Run 14 owed checks

| Item | Owner | Status | Default meanwhile |
|---|---|---|---|
| Counsel review of every default and notice wording in the pack | counsel | owed | Content is labelled unverified |
| Practitioner review of the shipped test vectors and every default (REF-26, Q11) | practitioner | owed | Parameter sets stay DRAFT |
| Content gates in part 4 | compliance manager | owed | Gates stay closed |
| Real-device offline behaviour (REF-72; only the server half is built) and the late margin | technician | owed | Server flags only |
| Packet timing on real data (REF-66, RPT-17), including the full-volume packet check | orchestrator | owed | The packet runs as built |
| Quick add taps and fields with a technician (Q14, REF-71) | technician | owed | One request carries the minimal appliance |
| Pressure class content: not shipped, source not read (Q19); REF-62 AC3 positive half needs a shipped class | counsel, technician | owed | The class check refuses nothing it cannot read |
| FX14-4 K8 pin | Developer | owed | Pin test written when the target is stable |
| Run 3 request-isolation order dependence (pre-existing) | Developer | owed | Run the class alone |

## 6. Open questions Q1 to Q20 (F5 file)

The "default" column was written by the Developer from the entries and the behaviour as built; the sources give no written default. Each default is a placeholder that its owner still has to confirm (owed), not a ruling and not a source statement.

Owner is who must answer. Default is what the product does meanwhile. All are owed.

| Q | Question | Owner | Default used meanwhile | Rows affected |
|---|---|---|---|---|
| Q1 | Clock start and day counting | counsel, environmental consultant | Start is the exceedance addition date; calendar days; start day is day 0; no weekend roll; stored as template parameters, unverified | REF-30, 31, 36 |
| Q2 | Follow-up test failure and restart | counsel, refrigerant coordinator | A failed test is recorded and shown; no automatic restart | REF-42, 44 |
| Q3 | Blends and which rule set applies | counsel | Customer-stated flag; two sets likely gives no provisional clock | REF-05 |
| Q4 | Contractor paperwork date | counsel | Clock starts on the service date; paperwork is an addendum | REF-14 |
| Q5 | Who loads and approves GWP and refrigerant lists | orchestrator, environmental consultant | Starter list, labelled, extendable by content version only | REF-06 |
| Q6 | Industrial process shutdown variant | counsel, refrigerant coordinator | Variant is a person decision with the request recorded | REF-40, 46 |
| Q7 | What an operating facility is | counsel | A site | REF-21 |
| Q8 | Mothball and day 1 | counsel | Schedule keeps running; the addition day is not day 1 | REF-18, 33, 48 |
| Q9 | ALD audit versus calibration | counsel | Relief needs both recorded | REF-50, 51 |
| Q10 | Related leak; exempt additions | counsel, refrigerant coordinator | Person links related repairs; exempt additions excluded from later sums | REF-18, 19 |
| Q11 | Rounding and window edges | refrigerant coordinator | Rounding and edges as coded and shown on screen; vectors draft | REF-18, 26 |
| Q12 | Corrected full charge date | refrigerant coordinator, counsel | Corrected value applies from its entered effective date, shown | REF-07 |
| Q13 | Cylinder and lot records | refrigerant coordinator | Records are optional, kept in pack tables | REF-15 |
| Q14 | Taps and fields in the field | technician | Minimal form; count is a human check | REF-71 |
| Q15 | Demonstrating four quarters | counsel, refrigerant coordinator | A person records the demonstration; no automatic relief | REF-48 |
| Q16 | Plan completion and rule set interaction | counsel | Both limits stored as parameters; the shorter is shown | REF-53 |
| Q17 | EPA platform and formats | environmental consultant | Readable package; no submission integration | REF-56 |
| Q18 | Authorized official signature | compliance manager | Signature in the product by the official role | REF-57 |
| Q19 | Certification card and pressure classes | technician, counsel | Card fields as typed; no pressure class shipped | REF-59, 62 |
| Q20 | State and local retention and reports | counsel | Shipped policy floors only; org period may lengthen | REF-64 |

R7 questions (owner orchestrator unless noted; all owed):

- R7-Q1: import acceptance by the same person who loaded it. Default: allowed, audited.
- R7-Q2: accepted in error. Default: a reversal row, never a delete.
- R7-Q3: instant for date-only rows. Default: treated as the start of the site-local day.
- R7-Q4: rows before the window. Default: stored, flagged, not calculated.

## 7. Operations

- E2E setup: seed and operator environment (FX14-8). The suite needs the Run 14 stack on its own ports and the demo seed.
- Walkthrough script: `frontend/e2e/run14-walkthrough.spec.ts` (FX14-12), ten steps, two named negatives, replay, summary line of unexpected failures.
- Known E2E classes: order-dependent request isolation (Run 3, pre-existing, owed above); live runs need one build at a time.
- Claude auth expiry window 2026-11-28 to 2026-12-01: re-login for sessions started inside it.

## 8. API and event catalog updates

- `docs/api/CHANGELOG.md`: additive Run 14 routes and fields, listed at Gate 4.
- Event catalog (`docs/audit/event-catalog.md`) families added in Run 14: `refrigerant.transaction.*`, `refrigerant.cylinder.*`, `refrigerant.rate.*`, `refrigerant.method.locked`, `refrigerant.status.restated`, `refrigerant.exceedance.*`, `refrigerant.extension.*`, `refrigerant.contractor.reminded`, `identity.qualification.suspended|reinstated|refused`, and `records.packrecord.attributes_applied`.
- R7 adds `refrigerant.import.committed|accepted|rejected`, `qualification.requirement.repaired`, `records.packrecord.printed`, and conditional `oos.episode.released`, as landed at Gate 4.
- Data dictionary and `table-registration.md` entries for `imported_history_row` and the R6 qualification status history table, as landed at Gate 4.
