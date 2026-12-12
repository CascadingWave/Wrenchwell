# Food pack (`food`)

Pack content version 1.0.6 (`backend/src/Wrenchwell.Packs.Content/food/food.pack.json`), release 0.2.0 (build run15). Rows FDA-01 to FDA-58 of the F2 file, built in Run 15 rounds R5 to R8.

Written by the Developer from the behaviour as built (decision register `docs/requirements/run15-decision-register.md`, architecture addendum `docs/architecture/Wrenchwell_Run15_Architecture_Addendum_v1.md`, `docs/api/CHANGELOG.md` Run 15 sections). This document holds no regulation text. A section number appears only on a line that starts with "Citation:". AI personas are lenses, not experts; nothing here is a legal or food safety sign-off, and every check a person still owes is listed in part 8.

## 1. What the pack does and does not do

The pack records, calculates and reminds. It never certifies compliance, and nothing in the product states that food, equipment, a plant or a record meets a requirement.

What it does:

- Classifies assets with three exclusive food-contact values (food-contact surface, food area with no product contact, not a food area), default unset, set and cleared by a person with a reason (FDA-05, FDA-06).
- Ships prompt lists for the customer to edit: hygiene-design review, lubricant and removed parts, clean and release, and a sanitation record shell (FDA-07, FDA-09, FDA-13, FDA-18).
- Warns when a part not recorded as food grade goes on a food-contact surface and tells the food safety role; keeps the part suitability class mismatch as a hard stop (FDA-08, FDA-10, PD22).
- Records broken and missing parts, corrective actions, corrections and records reviews as regulated pack records (FDA-11, FDA-39 to FDA-42).
- Keeps an instrument register and calibration records; compares readings with the customer's tolerance by a deterministic calculation with the formula shown; sets an out-of-tolerance instrument out of service and refuses its return without a pass (FDA-24 to FDA-28).
- Runs records review tasks on a clock, completed by a signed review record (FDA-36).
- Applies record quality rules: late entry with a reason, recorded-at from the database clock, performer by printed name, facility identity on print (FDA-46 to FDA-48).
- Lists outside records and imports history as non-regulated, labelled records (FDA-53), and offers a floor list (FDA-55) and nine reports (FDA-54).

What it does not do:

- It does not decide whether the food safety rule applies to a plant, a line or a record. The customer's counsel or food safety person decides; the applicability notice says so.
- It does not validate the system. Validation is the customer's duty; the validation support package is not a validation (PD18).
- It ships no rule text, no tolerance, no frequency and no interval. Sanitation and calibration schedules are the customer's PMs (FDA-17, FDA-25).
- It does not put an asset on hold by itself after a skipped release step; the person records any hold (PD23).
- It never imports a regulated Food record, and AI drafts nothing on a Food layout, review template or checklist template (`ai_draft` false).

Citation: 21 CFR 117 as retrieved 2026-10-30, counsel to confirm (pack citation and applicability notice)

## 2. Switching on and off

- The pack is switched on and off per organization and per site through the existing pack switch (PD32). Switch-on needs the applicability notice confirmed. Content is pinned at switch-on; a newer content version is adopted only by a person, with a field diff in the adopt preview (FDA-03, PD25).
- Where the pack is off at a site, Food routes answer the unknown-site 404 for that site, the calibration guards do not apply, and other tenants keep their behaviour (PD1, RC6).
- Switch-off blockers (PD29, FDA-57): open Food regulated records (broken part, corrective action, correction, records review), open review tasks of Food review templates only (F1708, never another pack's tasks; F1713, content 1.0.6: each Food review template opts in with `blocks_switch_off` true, and a pack whose review templates do not opt in is never blocked by its review tasks), and running Food clocks. The switch-off answers 409 `pack_switch_blocked` listing each item (kind, label, site, since). Closing the item, or cancelling it with a reason, clears it. Reassigning is not a pack-off state.
- After switch-off the records stay readable and exportable; creating a Food record answers 404.

## 3. Roles and permissions

Areas and verbs used by the pack:

| Area and verb | Used for |
|---|---|
| `food.view` | the Food screens and the floor list at the site |
| `food.create` | Food creation screens |
| `food.reclassify` | reclassify a correction or corrective action (checked in the service at the record's site) |
| `pack_records.view`, `pack_records.create` | read and create Food pack records, drafts from a source, the outside records import |
| `inventory.edit` | food grade on a part, instrument send-out, calibration records; approves the tolerance parameter set |
| `configuration.edit` | draft and approve the Food settings at the site |
| `reviews.view`, `reviews.approve` | the review queue, claim and extension |
| `records.export`, `reports.export` | instrument packet, site file and report exports |

Baseline roles and templates:

- The Administrator baseline gets `food.view`, `food.create` and `food.reclassify`; the Auditor baseline gets `food.view` (F1698). Existing organizations get it through the baseline upgrade. No other baseline role changes.
- Role templates: `food_safety` (per site, audience only: it names who is told and grants nothing) and `food_record_reviewer` (per site, view only plus review: `pack_records.view`, `food.view`, `reports.view`, `reviews.view`, `reviews.approve`).
- External auditors stay view-only and have no export route (403). The staff Auditor role exports (PD29).

Who cannot act (FDA-56, PD10):

- Where Food is on at the instrument's site, an API key, rule, job, AI or a person acting through an import, sync, rule or AI source is refused on the calibration record writers (403 `regulated_action_person_only`) and on the instrument flag (403 `protected_attribute_person_only`). Each attempt writes one `food.action.refused` row; a row that cannot be written answers 500.
- Calibration approval is person-only on every site (F1690).
- Food-contact flags, `food_grade`, `food.supports_preventive_control` and the protected attributes are person-only with a reason, on a dedicated audited route (PD22).
- An import creates only the two non-regulated types; a row naming a regulated type is a row error `regulated_type_not_importable`.
- No approval queue exists anywhere: a refused actor is refused with an audit row.

## 4. Record types, signing and addenda

| Type | Regulated | Slots and meanings | Notes |
|---|---|---|---|
| `food_broken_part` | yes | none | needs a food-contact or food-area flag on the asset; offers a corrective action draft |
| `fda_corrective_action` | yes | 1 "Decision recorded by" (decision recorded); 2 "Verified by" (action verified as done; the earlier signer is excluded) | draft, open, closed, reclassified |
| `fda_correction` | yes | 1 "Correction recorded by" (correction recorded) | draft, open, closed, reclassified |
| `fda_record_review` | yes | 1 "Reviewed by" (records reviewed) | its signature completes the review task; a reviewer without the customer's qualification gets a warning, not a block |
| `fda_outside_record` | no | none | reference only; the record is held elsewhere |
| `fda_imported_record` | no | none | imported, unsigned; excluded from Food reports and review triggers |

Signing:

- Every Food type ships at the `simple` level. A customer whose counsel decides a type needs the Part 11 style level sets it per type; the ceremony then comes from the regulated records pack (F2-Q10).
- The level in force at signing time applies, and each signature stores the level it was made under (R8 RC1, a ruling for Scott).
- Separation of duties is fixed in the slot rules with `allow_override` false. A locking signature needs the fields its locked status requires (422 `required_fields_missing`).
- The calibration record is the core record extended (PD26): occurred-at, procedure, reference standard, as-found and as-left, adjustment, environment when the setting asks. A correction of a calibration is a superseding record; both stay visible.

Record quality (FDA-46 to FDA-48):

- Occurred-at more than 5 minutes ahead of the server clock is refused (422 `occurrence_future_time`). An entry later than the late margin needs a reason (422 `occurrence_late_reason_required`); the record keeps a late-entry mark and the reason.
- Recorded-at is the database clock. Device time is evidence only (PD20).
- The performer is shown by the printed name stored at signing; a later deactivated user keeps the historical name. Initials, when the setting is on, are derived at display and never stored or used instead of the name.
- Prints and the calibration CSV carry the facility name and address and site-local times where Food is on.

Changes after closing:

- A closed regulated record takes dated addenda only (409 `record_sealed_regulated` with the addendum path). There is no reopen and no automated close.
- A person chooses correction or corrective action and may reclassify with an audited reason; both versions stay (PD28).
- Drafts from a failed or skipped step, an out-of-tolerance calibration, a broken part or a skipped release step exist only after the person confirms the offer (FDA-41).

Clean and release (FDA-13 to FDA-16, PD23):

- The clean-and-release list attaches by the food-contact flag. Each step is done or skipped with a reason; a skip raises a notice to the food safety role.
- Second-person verification of the release is a setting, default off. A release without a second person raises a notice.
- There is no automatic out-of-service hold.

Calibration and instruments (FDA-24 to FDA-35):

- The tolerance comparison is the registered calculation `tolerance_compare` v1, exact, with three modes (absolute, percent of reading, percent of span); the displayed rounding is data labelled unverified (F1684).
- Out of tolerance sets the instrument out of service (reason `out_of_calibration`) and notifies the food safety role in the same transaction. Every return path refuses a return without a later pass (409 `return_requires_calibration`, F1616).
- An instrument sent to a vendor is out of service with reason `at_vendor`; its return needs an approved vendor record with its certificate.
- The scan shows calibration status and pending release. A reading taken with an overdue or out-of-service instrument raises a notice.
- Equipment flagged as supporting a preventive control raises one notice per failure event (F1701).

Citation: 21 CFR 117.80 (broken part); 21 CFR 117.150 (corrective action); 21 CFR 117.150(d) (correction); 21 CFR 117.165(a)(4) (records review); 21 CFR 117.165(a)(1) and 21 CFR 117.190 (instrument class and calibration profile); 21 CFR 117.35 and 21 CFR 117.40 (prompt lists); all counsel to confirm

## 5. Settings

Every value change is a draft with a reason and an effective date, approved by a second person holding the setting's verb (the drafter cannot approve: 409 `approver_must_differ`). Source label: SME = a working default of the AI SME panel, to be set by the customer or a practitioner; INF = a product default with no source figure; counsel = counsel decides.

| Key | Default or none | Protected | Who approves | Source label |
|---|---|---|---|---|
| `food.release_verification_required` | false | yes | second person with `configuration.edit` at the site | INF |
| `food.calibration_environment_required` | false | yes | second person with `configuration.edit` at the site | INF |
| `food.late_margin_minutes` | 60 (0 to 1440) | yes | second person with `configuration.edit` at the site | SME |
| `food.show_initials` | false | yes | second person with `configuration.edit` at the site | INF |
| `food.floor_tap_target` | 3 (1 to 10) | no | second person with `configuration.edit` at the site | SME |
| `food.import_max_rows` | 5000 (1 to 20000) | no | second person with `configuration.edit` at the site | INF |
| `food.report_age_bands` | 7, 30, 90 days | no | second person with `configuration.edit` at the site | SME |
| Tolerance parameter set `food.calibration.tolerance_compare` | compare exact, display scale 6 | approved data | a person with `inventory.edit` approves the set | SME |
| Clock `food.review_7wd` | 7 working days, labelled unverified | content data | content adopt by a person | counsel |
| Clock `food.review_calibration` | 30 days placeholder, labelled unverified | content data | content adopt by a person | SME |

Citation: 21 CFR 117.165(a)(4)(i) (clock `food.review_7wd`, unverified, counsel to confirm)

## 6. Retention, export and packets

Retention (FDA-49, FDA-50):

- Slot 1 on `food_broken_part`, `fda_corrective_action`, `fda_correction`, `fda_record_review`, and on `calibration_record` of the Food monitoring instrument class: 2 years from the prepared date, floor 2 years, basis regulation, labelled unverified until a person checks it (HC2).
- Slot 2 on `calibration_record` of the Food monitoring instrument class (equipment adequacy): anchored by the instrument's retirement, disposal or the protected date `use_discontinued_on`, through the relation `calibration_record.asset`. A record has no end date until every applicable slot is anchored; a missing anchor shows "not set".
- The customer lengthens a period by a new policy version; a value below the floor is refused (422 `retention_below_floor`). Types are `purge: false`: there is no user delete, and the default after expiry is keep. A legal hold stops any purge.
- Outside and imported records are kept (keep true, anchored at creation).

Export and packets (FDA-51, FDA-52):

- Readable and electronic forms are printable HTML, CSV and JSON. There is no PDF.
- Instrument packet (`POST /exports`, kind `record_packet`, entity type `instrument`): instrument, calibrations, points, certificates, readings by instrument, impact lists, corrective actions, review tasks, retention, audit trail. Needs `records.export` at the site and `reports.export`. The cover lists records and does not state that any record or practice meets a requirement.
- Site file sections added: Food calibration, Food sanitation, Food corrective actions, Food lubricants, Food reviews.
- Every export writes its own audit event before streaming. Unknown, foreign and out-of-view instruments answer the same 404.

Availability:

- The 24-hour figure for making records available is the source's and the customer's duty; the product does not promise it.
- The product target is the packet budget: foreground at 2,000 rows or fewer, a background job above, a hard cap refused before the build, and a 60-second target for three years at one site. The target is unmeasured on real data (owed).

Citation: 21 CFR 117.315(a)(1) as retrieved 2026-10-30 (slot 1 figure, unverified, counsel to confirm); 21 CFR 117.315(b) as retrieved 2026-10-30 (slot 2 anchor `use_discontinued_on`, unverified, counsel to confirm)

## 7. Reports

Nine reports. Each reads only the caller's sites while the pack is on there, excludes imported rows, computes from instants at read, and shows its definition version and formula text beside the result. No report states a verdict.

| Code | Name | Definition version | Formula text |
|---|---|---|---|
| `food.unclassified_assets` | Assets with no food-contact classification | 1 | Every live asset at a site where Food is on that carries none of the three food-contact values (food-contact surface, food area with no product contact, not a food area). |
| `food.part_warnings` | Part warnings on food-contact assets | 1 | Every stored warning of the Food part checks (with the reason given and whether a notice went out), and every non-stock part line on an order of a food-contact surface asset, listed as not evaluated. |
| `food.part_approvals` | Part substitutions on food assets | 1 | Every alternate part substituted under the override on an order of a food-contact surface or food-area asset, with who approved it, when and the reason. A class mismatch is never listed: it stays refused. |
| `food.skipped_release_steps` | Skipped clean-and-release steps | 1 | Every step of a clean-and-release prompt list recorded as skipped, with the order, the asset, the step, the reason, who skipped it and when, whether the skip notice went out and the second-person state of the order's closeout. |
| `food.facility_repairs` | Facility repairs by food-safety relevance | 1 | Every work order whose food-safety relevance field is filled, with the area from its location, the date, the value and the status. |
| `food.instruments_no_schedule` | Instruments with no calibration schedule | 1 | Every measuring instrument with no active schedule that completes a calibration or accuracy check and no approved calibration record, and every instrument whose recorded next due differs from its schedule's due. |
| `food.sanitation_vs_due` | Sanitation done against due | 1 | Every sanitation work order of the site with its due date and the date it was completed, counted as on_time (completed on or before the due date), late (completed after it), not_done (open past it) or open. Cancelled and consolidated orders are listed in their own state and never removed from the list; what a cancelled or consolidated order counts as is your planner's decision, not the report's. |
| `food.corrective_actions` | Open corrective actions and corrections by age | 1 | Every corrective action and correction whose status is not a closing status, with its age in days from when it was opened (database clock) and its age band from the setting food.report_age_bands. Imported history is never listed. |
| `food.review_tasks` | Food review tasks due and late | 1 | Every open review task of a Food review template, with its due time from its clock and its state computed when the report is read: late when the due time has passed, due otherwise. The working-day counting of the clock is labelled unverified. |

The core calibration report rows carry the latest result (pass, fail, adjusted) and a result filter.

## 8. Known limits, deferred items and open questions

Known limits as built:

- A reading unit, once stored on a unitless step, makes a later revision with a different unit 422 `number_unit_mismatch`: a mistyped unit cannot be corrected by revision (F1691, Tier 2 follow-on).
- The free-text lubricant on a food-contact asset is not evaluated; the part warnings report lists it as not evaluated (PD22).
- The fourth food-contact value waits for a later content version (PD22).
- The superseded procedure revision retention anchor is not built (PD30).
- Not built on the screens: the procedure document-revision picker and a work-order "Record calibration" button (the form accepts a query prefill); offers and by-source on the calibration view; sanitation review templates (no sanitation record types, F1611).
- Initials are not a stored profile field; they are derived at display.
- The floor list runs in the browser; offline floor use is deferred (FDA-58).

Deferred rows (PD30; not built, no behaviour depends on them):

| Row | Title | Reason |
|---|---|---|
| FDA-12 | Lubrication points with approved lubricant per point | Could |
| FDA-20 | Toxic material storage flag and location check on receipt | Could |
| FDA-22 | Backflow and drain assets with inspection templates | Could |
| FDA-37 | Reanalysis trigger notice | Pack-2 |
| FDA-38 | Food safety plan as a document | Could |
| FDA-43 | No written procedure found flag on a corrective action | Could |
| FDA-44 | Changeover record | Pack-2 |
| FDA-45 | Link to the production schedule through the API | Could |
| FDA-58 | Offline use of calibration, sanitation and release checklists | offline needs native screens |

Rows held for R9 on the Orchestrator's GO (otherwise deferred with a reason at Gate 5): FDA-19 (cleaning and sanitizing agents), FDA-23 (cold storage device check), FDA-29 (impact list since last good calibration), FDA-30 (reference standards traceability).

### F2 open questions (recorded, never asked)

Short forms; the F2 file and the entry files hold the full text. The default is what the product does meanwhile, written by the Developer from the behaviour as built; it is not a ruling and not a source statement.

| Id | Question | For | Default meanwhile |
|---|---|---|---|
| F2-Q1 | Where monitoring records live (hold, link or import) | food plant QA lead | Listed as outside records or imported as non-regulated history; never imported as regulated |
| F2-Q2 | Prefix clash with the Regulated records mapping | Orchestrator | The build uses REC- for the regulated records pack and FDA- for Food |
| F2-Q3 | Who judges a hygiene-design review | plant engineer, QA | A starter prompt list for the customer to edit; who signs is the customer's |
| F2-Q4 | Realistic tool and fastener count | technician | The lubricant and removed-parts list and the broken part record; the form is unconfirmed |
| F2-Q5 | Who owns sanitation tasks | sanitation supervisor | Sanitation work orders are assigned like any work order |
| F2-Q6 | Cleaning verification tests recorded and units | sanitation lead, QA | The sanitation record shell is the customer's to fill; a unitless number step takes the unit from the person recording |
| F2-Q7 | Food safety plan inside a CMMS or reference only | QA lead | Reference only (control reference attribute); the plan document is deferred |
| F2-Q8 | Where a minor and isolated problem ends | counsel, QA | A person chooses correction or corrective action and may reclassify with a reason |
| F2-Q9 | Changeover records in a CMMS or production software | production manager | Not built (FDA-44 deferred) |
| F2-Q10 | When Part 117 records are also subject to Part 11 | counsel | Food types ship at the simple level; the customer may set the Part 11 style level per type |
| F2-Q11 | Which records are general adequacy for retention | counsel, QA | Slot 2 anchors on calibration records of the Food instrument class only |
| F2-Q12 | Whether sanitation, calibration and changeover checklists are regulated content for DI6 | Orchestrator | Read conservatively: AI drafts nothing on any Food layout or template |
| F2-Q13 | Rounding and tolerance conventions | metrologist | Exact comparison; displayed rounding labelled unverified |
| F2-Q14 | Whether the 7-working-day clock and "reasonable time" match how plants set review, and whether unread sections matter | counsel, QA | Both clocks ship as data labelled unverified; the calibration review clock is a placeholder |
| F2-Q15 | Sections not read relevant to maintenance records | Orchestrator | The notice lists them as not read; content is labelled unverified |

### Owed human checks (not done by AI personas; not a compliance sign-off)

| Id | Check | Owner | Default meanwhile |
|---|---|---|---|
| HC1 | Counsel reviews the notices, the banned-words list and the Part 117 tripwire patterns (PD24) | counsel | Notices ship as placeholders marked counsel to confirm |
| HC2 | A person verifies the 2-year retention figure and the 7-working-day figure and their citations against the primary source (ecfr.gov) before the release gate and sets `effective_from` | food safety person | Both figures ship as data labelled unverified |
| HC3 | A metrologist reviews the tolerance modes, the rounding rule and the self-test vectors (F2-Q13) | metrologist | Exact comparison; displayed rounding labelled unverified; vectors draft |
| HC4 | A practitioner sets the floor tap target and times a real routine closeout | practitioner | Working default 3, data |
| HC5 | The customer validates (installation and operational qualification, F3-Q9) | customer | The validation support package is shipped and is not a validation |
| HC6 | Counsel answers F3-Q3 to F3-Q7 before any Part 11 style claim | counsel | Food types stay at the simple level |
| HC7 | A planner decides the sanitation completion counting | planner | The report lists cancelled and consolidated orders in their own state |
| HC8 | The Orchestrator listens to the narrated demo and decides on sharing | Orchestrator | The demo is not shared |
| HC9 | A QA lead reads the first printed record, packet cover and report for wording | QA lead | Wording scans in the structural suite only |
| HC10 | A real-device run of the floor list in a wet environment (not testable by script) | technician | Browser run only |
| HC11 | The Orchestrator confirms the late margin default and the report age bands (SME items) | Orchestrator | 60 minutes; bands 7, 30, 90 days |
| HC12 | A person confirms which records count as general adequacy (F2-Q11) | counsel, QA | Slot 2 anchors on calibration records of the Food instrument class only |
