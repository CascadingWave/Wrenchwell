---
id: REF-43
title: "Initial verification test record, and a warning when refrigerant is added before it"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R4"
status: Resolved
source: "F5 file row REF-43 (F5-REF-43-1..2); grounding G3 (REF-43)"
tag: PARTIAL
decisions: ["RR12", "RR5", "RR6", "RR23 (stamps, R6)", "RR29", "D6"]
owner-overlap: "REF-09 and REF-14 (R1 observer chain, the posting unit), REF-33 (R3: a held initial test starts the follow-up clock), REF-42 (leak link), REF-44, REF-60 (R6 performer stamps), REF-67 (R7 dashboard)"
screens: ["refrigerant/exceedances/:id (tests, warnings)", "refrigerant/exceedances (tile added before test)"]
components: ["pack_record_entry kinds initial_test and addition_warning", "ExceedanceWarningObserver", "config list refrigerant_test_methods", "ExceedanceEntryHook", "dashboard tile refrigerant.added_before_test"]
---

# REF-43 - Initial verification test record

## Requirement

**Initial verification test record.** Per leak: date, test type from the content list [V S84 84.102 follow-up test methods: soap bubbles, electronic or ultrasonic detectors, pressure or vacuum tests, fluorescent dye and black light, infrared, handheld gas detectors], result (held / not held), who, certification. A **warning, never a block**, shows when a refrigerant addition posts on an appliance with an open repair chain and no successful initial test [V S84 84.106(e)(1)(i), (ii): test before adding refrigerant]; the warning is stored on the transaction. Acceptance (F5): addition posted before the test: saved, flagged "added before initial verification test", listed on the compliance dashboard.

Priority: Must (Pack-1). Source (F5): S84 84.106(e)(1), (l)(7); S82 82.157(e)(1), (l)(5). Open question: none.

## Grounding

Tag: PARTIAL. Source: G3 REF-43 and REF-43-1/2.

- Tests are entries (kind `initial_test`) with fields from layout data: test type from a config list, result as entry status, performer `user_ref`, `list` and `requires_verb` field kinds (Run 12). A test entry points to its leak by `ref_entry_id`.
- F5-REF-43-1: a transaction post has no layout or warning field, and the transaction table is append-only (RR5): the "stored on the transaction" wording cannot be met literally. Design (deviation): the posting transaction runs an observer (`ExceedanceWarningObserver`, registered on R1's `IRefrigerantTransactionObserver`, after the R2/R3 runner and before the exceedance creation observer); the warning is an entry `addition_warning` on the open exceedance record, referencing the transaction id, written in the posting person's own request (entries are human actor, the poster is a person). The transaction stays untouched; the transaction view reads the flag through the record.
- F5-REF-43-2: entry `occurred_at` is NOT NULL, but the late-entry flag exists on `pack_record` only; a late test carries a `late_reason` field.
- RR6: recording is never blocked; the warning only informs. D6 style: warn, never block.
- The follow-up clock start from a held initial test is R3's hook (C-R3 item 5); R4 verifies the integration.

## Design

- Entry kind `initial_test` (spec 2.2): `leak_entry_id`, `test_method` (list `refrigerant_test_methods`, starter, citation property), `performer`, `performer_cert` (stamp, R6), `normal_operation_date` optional, `late_reason`; status `held` or `failed`; `performed_on` is derived from `occurred_at` in the site zone.
- Layout rules: `occurred_at` not in the future (DB clock plus 5 minutes tolerance from a setting); `late_reason` required when `occurred_at` is older than the late margin (`refrigerant.late_margin_minutes`, R2 key); test type must be in the list.
- Warning observer: `ExceedanceWarningObserver.OnPostedAsync(row)` runs for `direction = add` rows in the posting unit, after the leak-rate runner and BEFORE the creation observer (order matters: the chain this addition may create must not warn about itself). It finds the appliance's open chains (outcome `open`, repair clock not closed) without an `initial_test` `held` entry (for any leak) and writes one `addition_warning` entry per chain, unique by `(record, transaction_id)` (replay writes one). It never blocks and never fails the post; a failure of the observer rolls back with the posting (atomic) so no half state exists. Audit `refrigerant.exceedance.addition_flagged`.
- Tile `refrigerant.added_before_test` (count of open `addition_warning` entries) on the compliance dashboard through the report source `pack_refrigerant_exceedances`; acknowledging the warning (status `acknowledged`, reason) is a person's act with `refrigerant.create`.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Technician lens (Marcus Reyes persona): when the compressor is down and the store is warming, he adds gas first and tests later; the app must save the addition, flag it and never block it [INF].
- Compliance lead lens: the flag is a to-do for the manager, not a verdict; wording says "added before initial verification test", never "violation" [INF].
- Counsel lens: the product records the sequence, counsel reads it (no interpretation) [V F5].

## Acceptance

### REF-43-AC1: initial test recorded with the required fields
- **Given** an exceedance at RK-1A with leak 1 and Marcus Reyes (`refrigerant.create`)
- **When** he adds an `initial_test` for leak 1, method "Electronic detector" from the list, `occurred_at` 2027-03-12 09:40 site time, status `held`
- **Then** the entry stores date 2027-03-12, method, result held, performer Marcus and certification stamp fields (empty until R6 fills them), `records.packentry.added` is written, and the leak shows the test

### REF-43-AC2: addition before the initial test is saved, flagged and listed (source acceptance)
- **Given** an open chain on RK-1A with no held initial test
- **When** Marcus posts an addition of 6 lb on 2027-03-10
- **Then** the addition is saved (no block), an `addition_warning` entry for that transaction exists on the exceedance with text "added before initial verification test", `refrigerant.exceedance.addition_flagged` is written, and the tile `refrigerant.added_before_test` and the compliance dashboard list the appliance

### REF-43-AC3: no warning when it does not apply
- **Given** RK-1A with a held initial test on 2027-03-12, and RK-5 with no open chain
- **When** an addition is posted on each on 2027-03-14
- **Then** neither gets a warning entry

### REF-43-AC4: a failed initial test does not reset the window
- **Given** the repair clock due 2027-03-31 and a `failed` initial test on 2027-03-13 (day 12)
- **When** a second initial test on 2027-03-21 (day 20) is recorded `held`
- **Then** the repair clock due is still 2027-03-31 and the follow-up clock (R3) starts from 2027-03-21 and is due 2027-03-31; the failed test stays in the list

### REF-43-AC5: method, date and late reason rules (negative)
- **Given** the record
- **When** Marcus saves a test with a method not in the list, one dated tomorrow, and one dated 40 days ago without a late reason
- **Then** each is 422 with the field named and nothing is saved; with a late reason of 3 to 500 characters the old one saves and is shown "late entry"

### REF-43-AC6: replay and double post
- **Given** the posting of AC2 sent five times with the same operation id and a second posting of the same transaction through the offline queue
- **When** the calls arrive
- **Then** one transaction and one warning entry exist

### REF-43-AC7: permission and isolation with negative control
- **Given** a user without `refrigerant.create`, an API key, Ravi Shah (Depot South only) and Nadia Cole (Bravo)
- **When** each adds a test or acknowledges a warning on Alpha's Harbor record
- **Then** the user gets 403, the API key is refused, Ravi and Nadia get 404 with the same body; negative control NC1: Marcus adds a test, 200; NC2: Marcus acknowledges a warning with a reason, 200

## Deferred

Performer certification stamps and the apprentice supervisor fields are R6 (REF-59 to 63). The warning for certification mismatch is R6. The shipped list of test methods is starter data until a practitioner reviews it.
