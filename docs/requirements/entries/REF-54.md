---
id: REF-54
title: "Plan relief and schedule extension requests with their clocks"
module: "Pack C Refrigerant (REF)"
priority: Should
phase: run14
slice: "F5"
round: "R5"
status: Resolved
source: "F5 file row REF-54 (S84 84.106(h)(5)(ii), (i), (m)(2), (m)(3), (l)(9); S82 82.157(i)); grounding G4 (REF-54)"
tag: PARTIAL
decisions: ["RR12", "RR13", "RR16", "RR20", "RR21", "RR4"]
owner-overlap: "REF-53 (plan and its date), REF-46 extension request (R4, a different request kind), REF-33 chaining (R3), REF-56 data packages, REF-57 official signing (same round)"
screens: ["Plans and requests (refrigerant/plans/:id)", "EPA packages and submissions (refrigerant/epa)"]
components: ["plan_relief_request and schedule_extension_request record types", "clock templates ref84.relief_request, ref84.second_industrial_request (R3, started by on_create effects), ref84.schedule_extension_request (R3, engine-started)", "request_number field", "config list ref_epa_notice_kinds"]
---

# REF-54 - Plan relief and schedule extension requests with their clocks

## Requirement

**Plan relief and schedule extensions.** Data packages and clocks for: the request to be relieved of the plan, made within 180 days of the plan date when the appliance no longer exceeds and all leaks will be repaired within a year; the request for more than one year, made within seven months of discovering the exceedance; the industrial process conditions and the second request before the end of the ninth month. EPA notice windows (60 days) are recorded as information.

Priority (F5 file): Should (Pack-2)

Source (F5 file): S84 84.106(h)(5)(ii), (i), (m)(2), (m)(3), (l)(9) [V]; S82 82.157(i)

Open question (F5 file): S82 82.157(i)(1) and (3) (18-month and federal extensions) depend on sections not read (Q16)

## Grounding

Tag: PARTIAL (records and clocks REUSE; the request record rides the same signing and clock glue as REF-53).

- Month-based clocks: `duration` unit `months` (`M046:263`, `ck_clock_template_version_unit`), counting keys and site-local dates (`SiteDateMath`, PLN-09).
- Start from a record field date: Run 13 FL21 "event start taken from a record field-date" (`ClockEventStarter.cs:311-373`).
- Submission and EPA notices are information only: fields kept as dated facts; the product says "no EPA notice recorded" (RF7, RR16), never "approved".

F5- findings (G4):
- F5-REF-54-1: "seven months" and "nine months" are plain `duration/months` clocks and work today; only the fixed March 1 date needs the handler keys of RR12.
- F5-REF-54-2: the due date of the plan moves "only after the submission date is recorded within the request clock" (RF7); the clock extension service has no precondition link to a record. R4's REF-46 builds the recorded-submission action for the repair due date (RR16). This spec does NOT move the plan completion due date (deviation from G4's suggestion to reuse it): R5 records the request and its clock only; moving a plan date is Q-R5-7.
- F5-REF-54-3: three request kinds with different parents (plan, exceedance): `plan_relief_request` and `schedule_extension_request` (with `request_number` 1 or 2), each linked by `pack_record_link` role `plan` or `exceedance`. R4's `refrigerant_extension_request` (repair extension, REF-46) is a different type and stays in R4.
- Risk: day counting (RF4) is counsel-pending; templates carry `counting_status unverified`.

## Design

- Content: record types `plan_relief_request` and `schedule_extension_request` (regulated, lock on signing, official slot, `restrict_signing_to_templates [authorized_company_official]`); layouts carry the source field lists as data labels with citations (the content author loads them from the source at authoring time; the spec fixes the mechanism), `late_flag` (system), `epa_notice_info` (list item of notice windows, information); clock templates are shipped by R3 (marked hook R5 except the first one): `ref84.schedule_extension_request` (7 months from the exceedance date, started by R3's engine on the exceedance, so R5 starts nothing for request number 1 and the record shows that running clock), `ref84.relief_request` (180 days from the plan date, started by the `on_create` effect of a `plan_relief_request` draft with start_at the linked plan's `plan_date`, start key `relief:<plan record id>`), `ref84.second_industrial_request` (9 months from the exceedance date with `end_inclusive false`, "before the end of the ninth month", started by the `on_create` effect of a `schedule_extension_request` with number 2, start key `second_request:<exceedance id>`); all with citation, `counting_status unverified`, pause and resume per the R3 mothball filter.
- Create: the relief and second-request clocks start when the draft is created and count from the plan date or exceedance date (not from creation); a draft created after the due is allowed with `late_flag` set and a late reason; never blocked, never silently clamped.
- Signing: the official (REF-57); no signature, no lock.
- Nothing moves: signing or recording a request does not change the repair due date, the plan completion due date or any other clock in R5; the response and screens say "no EPA notice recorded"; the 60-day EPA windows are a content list shown on the record.
- Package: REF-56 builds the data package per notice kind; the submission record is REF-56.
- Audit: existing record, signature and clock events; `records.packeffect.applied` only where an effect runs (none for these types). Permissions: `refrigerant.create` to draft; official to sign.
- Retention: R6 defaults. Migrations: none.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette Landry [SME]: the seven-month request is for a plan that cannot finish in a year; people forget it exists until month nine; the clock on the exceedance is the only reminder they get [INF].
- Walter Fontaine [SME]: the product must not say a request was granted or refused; EPA's answer is a document the customer attaches (REF-56) [INF].
- Anil Raman [SME]: start the clock from the exceedance date even when the request is drafted months later; otherwise the number lies [INF].

## Acceptance

### REF-54-AC1: schedule extension request due seven months after the exceedance (source acceptance)
- **Given** Alpha, exceedance dated 2027-03-31 on RC-204 (R3's engine started the clock `ref84.schedule_extension_request` at the exceedance) and Marcus Bell with `refrigerant.create`
- **When** Marcus creates a `schedule_extension_request` draft (request number 1) on 2027-04-10
- **Then** no second clock is started, the draft shows the existing clock due 2027-10-31 by the month rule (counted from 2027-03-31, not from 2027-04-10), and a second case with exceedance 2027-07-31 is due 2028-02-29 (month-end clamp in a leap year)

### REF-54-AC2: relief request due 180 days from the plan date
- **Given** the plan of REF-53 signed 2027-05-20
- **When** Marcus creates a `plan_relief_request` draft on 2027-06-01
- **Then** the clock is due 2027-11-16 (180 days, start day 0, last day inclusive); a draft created on 2027-11-20 is accepted with `late_flag` true and a required late reason, and nothing is blocked

### REF-54-AC3: second industrial request before the end of the ninth month
- **Given** exceedance 2027-01-31 and a first request with number 1
- **When** a second draft with request number 2 is created
- **Then** the clock `ref84.second_industrial_request` starts once (start key `second_request:<exceedance id>`, replays return it) with the due date from R3's template (9 months from 2027-01-31, `end_inclusive false`; the vector is pinned from R3's `ClockDateTests`, reading 2027-10-31 as the due date and 2027-10-30 as the last day inside the period), and the first request's clock is unchanged; a third draft with number 3 is 422

### REF-54-AC4: recording a request moves no date and never says approved
- **Given** a signed relief request and a signed schedule extension request for EX-2027-007
- **When** the records are signed and an EPA reply document is later attached through REF-56
- **Then** the repair clock, the plan completion clock and the inspection schedule keep their due dates, the screens read "no EPA notice recorded" and never "approved" or "granted" (wording scan over the pack file and strings), and the 60-day notice windows show as information only

### REF-54-AC5: signing and isolation (negative)
- **Given** Dev Patel (planner with `pack_records.sign`), Rita Vasquez (official at Cold Store 2), Bravo's administrator
- **When** Dev signs a request, Rita signs, and Bravo opens the request id
- **Then** Dev is 403 `template_required`, Rita's signature locks the request, Bravo gets 404 with the same body as a missing id; NC1 (Marcus reads, 200), NC2 (Rita signs, 200)

### REF-54-AC6: replay and concurrency
- **Given** a request draft ready to create
- **When** the create call is sent five times with the same client operation key, and two coordinators create a number-1 request for the same exceedance at once
- **Then** one record and one clock exist for the key; the race yields one number-1 request per exceedance (unique `source_ref request:<exceedance id>:<number>` and the start keys above) and the second is 409 `request_exists`; a failing audit writer rolls back the record and the clock start

## Deferred

Moving the plan completion due date after a recorded schedule extension (Q-R5-7; would reuse R4's recorded-submission action with a plan-completion target and a content cap, not built here); the 18-month and federal extension of the 82.157 set (sections not read, Q16); EPA windows as clocks (information only).
