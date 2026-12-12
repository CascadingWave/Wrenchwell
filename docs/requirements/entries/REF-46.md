---
id: REF-46
title: "Extension request record, request clocks, computed cap and recorded submission"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R4"
status: Resolved
source: "F5 file row REF-46 (F5-REF-46-1..4); grounding G3 (REF-46), G4 (REF-54 seam)"
tag: NET-NEW
decisions: ["RR12", "RR16", "RR20", "RR27", "RR29", "PLT-04", "RF7"]
owner-overlap: "REF-40 (variant, cap 180 or 270), REF-54 (R5: schedule extensions reuse the recorded extension port), REF-57 (R5: authorized official signs the request), REF-56 (R5: EPA data package), REF-37 (the only route that moves a date), REF-29 (R3 templates and the cap template)"
screens: ["refrigerant/extension-requests/:id", "refrigerant/exceedances/:id (extension requests)"]
components: ["pack record type refrigerant_extension_request", "ExtensionRequestService", "cap clock ref84.extension_cap_components (second_input_local_date, M251)", "IRecordedClockExtensions.ApplyAsync (ApplyRecordedExtensionAsync)", "work_order_clock_extension status recorded (M253)", "POST /refrigerant/exceedances/{id}/extension-requests", "POST /refrigerant/extension-requests/{id}/delivery, /estimate-changes, /submissions"]
---

# REF-46 - Extension request record and clocks with computed cap

## Requirement

**Extension request record and clocks.** A request holds the condition (radiological contamination; other law makes repair impossible; components unavailable) and the fields the source lists [V S84 84.106(f)(4)]: facility identity and address; owner or operator; leak rate; method used for leak rate and full charge; exceedance date; leak locations so far; repairs so far with dates; reasons more time is needed; estimated completion; signature of an authorized company official (REF-57). The request has its own clock (30 days, 120 with a shutdown, from the exceedance) and a notice clock for a changed estimate (30 days). For the components condition the code computes the **cap**: 30 days after delivery, **not to exceed 180 days (270 with a shutdown) from the exceedance** [V S84 84.106(f)(1)(iii)]. For the other conditions the source gives "to the extent needed" and no number, so no cap is computed. The customer enters the date it submitted the request and any EPA notice. **The repair due date moves to the stated date only after the submission date is recorded and within the request clock** [U]; a late request is flagged and does not move the date. The screen never says "approved": it shows "no EPA notice recorded". Acceptance (F5): exceedance 1 March, parts promised 20 May, delivered 18 May: cap = lesser of 17 June and 28 August (1 March plus 180 days); a request filed 3 April (day 33) is flagged late.

Priority: Must (Pack-1). Source (F5): S84 84.106(f), (m)(1), (l)(13); S82 82.157(f)(1) to (4). Open question: effect of a late or unanswered request; the pack does not interpret "considered approved" (Q6).

## Grounding

Tag: NET-NEW (clock action), PARTIAL (record). Source: G3 REF-46; G4 REF-54-2.

- The cap arithmetic is built: a capped template (length 30 days, cap 180, anchor `second_input`), `ClockCapAnchors.SecondInput`, `ComputeDue(rule, exceedanceDate, calendar, deliveryDate)` returns Due, Cap, CapWon and lines (`Work.Contracts/ClockContracts.cs:41-45,79-150`; cap always counted from the START, lesser wins). The acceptance verifies by arithmetic.
- F5-REF-46-1: no stored home for the second input on a subject clock (`StartDeadlineClock.SecondInputLocalDate` is on the WO route; a template that needs it throws without it). RR16: the cap is computed on the EXTENSION RECORD; the delivery entry holds the second input and the result lines. (RR12's "second date of a cap lives on the clock" is R3's engine item; R4 does not depend on it.)
- Core extension is an internal approval flow (`RequestExtensionCoreAsync`, `DecideExtensionCoreAsync`: requested, then approved or refused by ANOTHER person, `extension_max_count`) and says "approved"; REF-46 records what the customer submitted to EPA, no internal approver. RR16: a "recorded submission" action that does not use the core flow.
- Signing: `record_signature.signer_user_id` is NOT NULL (`M089:157`), so an official without an account cannot sign in the product (CG10); REF-57 (R5) enforces the slot signers on the signing path. R4 declares the slot and that the request cannot be final without it.
- The notice clock starts from an entry event (F5-REF-46-4: needs a hook); R4 starts it in the service that adds the `estimate_change` entry.
- G4: R5's REF-54 reuses this seam; there must be no second extension path.

## Design

- Record type `refrigerant_extension_request` (spec 2.3): condition list, F5 field list prefilled from the exceedance and appliance (leak rate and method read from the record, leaks and repairs read from entries at view time), estimate, official slot. Entries `delivery`, `estimate_change`, `submission`.
- Creation (`ExtensionRequestService`): creates the record, links the exceedance, finds the request window clock `ref84.extension_request` that the R3 engine started on the exceedance (start = the exceedance date, the chain's variant; if it is absent the service starts it inline with the same key), so a request created after the window is shown "late" from the start; the window is informational (content `optional` list) and nothing is auto-approved.
- `delivery` (condition components only): `promised_on`, `delivered_on`; the service starts (or corrects, kind `second_input`) the cap clock `ref84.extension_cap_components` (R3 ships the capped template; R3 C5: R4 adds the second-input column) as a review task on the request record, with the version in force on the EXCEEDANCE date, start = exceedance date, second input = `delivered_on` (or `promised_on` marked "based on promised date") and the chain's variant cap; its due is the cap; the result lines (length date, cap date, which won, from `ComputeDue`) are stored on the entry. The cap clock is informational (content `optional` list: no overdue notice) and closes when the repair clock is satisfied. Other conditions: no cap, wording "to the extent needed, no number in the source".
- `estimate_change`: adds the entry and starts the notice clock (start = the change date, variant of the chain).
- `submission` (`submissionKind` `request` or `estimate_notice`): person with `refrigerant.edit` and `clocks.administer`; `submitted_on` not before the exceedance date and not in the future (DB clock, site zone); computes `late` = `submitted_on` after the due of the matching request or notice clock; when on time and `estimated_completion` (or the new estimate) is later than the current due and not later than the cap (when a cap exists) it calls `IRecordedClockExtensions.ApplyAsync` for the repair clock; when late it flags and does not move; when beyond the cap it refuses with 422 `beyond_cap` and shows the cap date. The request clock is satisfied by an on-time submission; a late submission closes it with the lateness recorded.
- `ApplyRecordedExtensionAsync` (Work): checks the new due is later than the current due, the optional `requestClockId` clock's due is not past `submittedOn`, the cap; writes a `work_order_clock_extension` row with status `recorded`, `source_pack_record_id`, `submitted_on`, no approver (M253), previous and new due kept, audit `clocks.extension.recorded`. The core extension path stays refused (`extension_max_count 0`).
- Wording rules: "no EPA notice recorded" or "EPA notice recorded on <date>"; the strings `approved`, `granted`, `accepted by EPA` do not appear (structural scan over the strings file, the pack JSON and API messages).
- Nothing is sent outside (PLT-04); `submission.channel` is free text the customer types.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Technician lens (Marcus Reyes persona): a back-ordered part is a real week; counsel decides what a late request means, not the app [V F5 section].
- Compliance lead lens: the app must show "no EPA notice recorded", never imply a decision EPA did not give [V F5 RF7].
- Counsel lens: "considered approved" after 60 days is not interpreted by the pack (Q6) [U].

## Acceptance

### REF-46-AC1: components condition, cap is the lesser of the two dates (source acceptance)
- **Given** an exceedance at RK-1A with start 2027-03-01, a request for condition `components_unavailable`, Elena Marsh with `refrigerant.create`
- **When** she records `promised_on` 2027-05-20 and then `delivered_on` 2027-05-18
- **Then** the first result shows cap 2027-06-19 labelled "based on promised date"; after delivery the stored lines show the length date 2027-06-17 (18 May plus 30 days), the cap date 2027-08-28 (1 March plus 180 days), the cap that applies 2027-06-17, and which rule won; the lines are stored on the `delivery` entry

### REF-46-AC2: a request filed on day 33 is flagged late and does not move the date (source acceptance)
- **Given** the request clock due 2027-03-31 (30 days from 1 March, no shutdown) and the repair clock due 2027-03-31
- **When** Elena records a `request` submission on 2027-04-03 with estimated completion 2027-06-15
- **Then** the submission shows `late` true, `moved_due` false, the repair clock due is still 2027-03-31, the request clock is closed with the lateness recorded, `refrigerant.extension.submission_recorded` is written with `late` true, and the screen says "no EPA notice recorded"

### REF-46-AC3: an on-time recorded submission moves the due date, with no approver
- **Given** the same request, today 2027-03-25
- **When** Elena records a `request` submission on 2027-03-25 (channel "Submitted through the EPA reporting portal", `epa_notice_on` empty) with estimated completion 2027-06-15, and the cap from delivery is 2027-06-17
- **Then** the repair clock due moves to 2027-06-15, one `work_order_clock_extension` row has status `recorded`, `submitted_on` 2027-03-25, the request record id and no approver, `clocks.extension.recorded` is written, the old due 2027-03-31 stays visible, the request clock is satisfied, and no text on screen says "approved"

### REF-46-AC4: beyond the cap is refused (negative)
- **Given** the cap 2027-06-17 of AC1
- **When** Elena records an on-time submission with estimated completion 2027-06-30
- **Then** the call is 422 `beyond_cap` naming the cap date, the repair due is unchanged, and no extension row exists; with the shutdown variant (cap 270 days, 2027-11-26) and delivery on 2027-11-10 the cap that applies is 2027-11-26 (10 December is later), and an estimate of 2027-11-26 is accepted

### REF-46-AC5: other conditions carry no cap
- **Given** a request with condition `other_law_makes_repair_impossible`
- **When** Elena records an on-time submission with estimated completion 2027-09-30
- **Then** no cap is computed ("to the extent needed; no number in the source"), the repair due moves to 2027-09-30, and the delivery route for this condition is 422

### REF-46-AC6: the estimate changes and the notice clock
- **Given** an extension recorded to 2027-06-15
- **When** Elena adds an `estimate_change` to 2027-07-10 on 2027-06-01
- **Then** the notice clock starts 2027-06-01 and is due 2027-07-01 (30 days); an `estimate_notice` submission on 2027-06-20 moves the repair due to 2027-07-10 only if it is within the notice clock and within the cap, otherwise it is flagged late or refused as in AC2 and AC4

### REF-46-AC7: the core flow cannot be used, only a person can record (negative)
- **Given** Tom Becker (`work_orders.create`, `pack_records.sign`, no `refrigerant.edit`), an API key and an automation rule
- **When** each posts a submission or calls the core `POST /clocks/instances/{id}/extensions`
- **Then** Tom gets 403, the key and rule are refused with `refrigerant.exceedance.action_refused`, the core route is refused ("allows no extensions"), no due date moves

### REF-46-AC8: replay, concurrency and isolation with negative control
- **Given** the submission of AC3 sent twice with the same operation id, two persons recording the same submission at once, Ravi Shah (Depot South only) and Nadia Cole (Bravo)
- **When** the calls arrive and Ravi and Nadia call the submission and read routes
- **Then** one extension row exists (replay returns the stored result, the race gives 409 `duplicate_submission`), Ravi and Nadia get 404 with the same body; negative control NC1: Elena at Harbor records, 200; NC2: Marcus reads the request, 200

## Deferred

Signing as authorized company official on the signing path is R5 (REF-57); the EPA data package (REF-56) and schedule extension requests (REF-54) reuse `IRecordedClockExtensions`. The effect of a late or unanswered request and "considered approved" (Q6) are not interpreted.
