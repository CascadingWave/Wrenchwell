---
id: REF-42
title: "Leaks are listed one by one on the exceedance"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R4"
status: Resolved
source: "F5 file row REF-42 (F5-REF-42-1..3); grounding G3 (REF-42)"
tag: REUSE
decisions: ["RR12", "RR3", "RR23 (stamps, R6)", "RR29"]
owner-overlap: "REF-41 (the record), REF-43 and REF-44 (tests linked to a leak), REF-47 (flags), REF-66 (R6 packet lists every leak), WOM-20 (failure codes), REF-60 (R6 performer stamps)"
screens: ["refrigerant/exceedances/:id (leaks and tests)"]
components: ["pack_record_entry kind leak", "PackRecordEntryService.AddAsync and ChangeStatusAsync", "POST /pack-records/{id}/entries", "PATCH /pack-records/{id}/entries/{entryId}/status", "config lists refrigerant_leak_components, refrigerant_not_repaired_reasons"]
---

# REF-42 - Leaks are listed one by one

## Requirement

**Leaks are listed one by one.** An exceedance holds a list of leaks: location, status (identified, repaired, not repaired with a reason), repair date, and the verification tests linked to that leak [V S84 84.106(e): tests on "each leak that was repaired"; (l)(7): "location(s) of all repaired leaks"]. A certified technician identifies the locations by a leak inspection [V S84 84.106(d)(1)]. Acceptance (F5): two leaks, one repaired and tested, one not repaired with a reason; the packet lists both.

Priority: Must (Pack-1). Source (F5): S84 84.106(d)(1), (e), (l)(7); S82 82.157(d)(1), (l)(5). Open question: none. Anil lens (F5 section): optional failed component and failure code per leak, never in any clock.

## Grounding

Tag: REUSE (entries) with pack layout data. Source: G3 REF-42.

- `app.pack_record_entry` (`M113:68-98`): entry_kind, seq, fields, status, `ref_entry_id` (a test entry points to its leak), actor user (human only), `occurred_at`, status history with `status_reason` 3 to 500 chars, `post_lock`. `PackRecordEntryService.AddAsync/ChangeStatusAsync` (`Retention/PackRecordLinksEntries.cs:267`); routes `POST /pack-records/{id}/entries`, `PATCH .../entries/{entryId}/status`; audit `records.packentry.added` (payload entry_kind, seq, status, fields, occurred_at). Pattern users: `LockoutRecordService`, `DeviationService`.
- F5-REF-42-1: statuses map to entry status plus `status_reason`; identification by a certified technician = a link to the leak inspection work order (role `leak_inspection`) and a `user_ref` field. F5-REF-42-2: once the record locks, entries change only for `post_lock` kinds, so leak and test kinds are `post_lock`. F5-REF-42-3: failure code (`Work/FailureCodeService.cs`) and the component list use a config list (S33 list field kind).

## Design

- Layout entry kind `leak` (spec 2.2): `location` required; `component` list; `failure_code` optional; `identified_on`; `identified_by` user_ref (stamp fields from R6); `repaired_on` required when status `repaired`; `not_repaired_reason` required when `not_repaired` (list `refrigerant_not_repaired_reasons` or free text 3 to 500); `significant_contributor`, `no_more_time_needed` booleans (REF-47). Statuses `identified`, `repaired`, `not_repaired`.
- Entries are added by `refrigerant.create` (layout `requires_verb`), person only (entries are human actor by CHECK).
- A follow-up test recorded `failed` sets linked `repaired` leaks back to `identified` with a status reason naming the test (REF-44 hook).
- The exceedance detail lists every leak with its tests (entries whose `ref_entry_id` is the leak); the packet (R6) reads the same view.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Technician lens (Marcus Reyes persona): leaks get added one at a time on the roof with a phone; location text must be quick, the component list a tap [INF].
- Reliability lens (Anil Kapoor persona): the component list is the best failure data a cooler produces; keep it optional and never tie it to a legal date [V F5 section].
- Compliance lead lens: "not repaired" without a reason is an audit finding; make the reason required [INF].

## Acceptance

### REF-42-AC1: two leaks, one repaired and tested, one not repaired with a reason (source acceptance)
- **Given** an exceedance at RK-1A, Marcus Reyes (`refrigerant.create`)
- **When** he adds leak 1 "Condenser coil, row 3 return bend" (component condenser, identified 2027-03-02), leak 2 "Liquid line, north wall sleeve" (identified 2027-03-02), changes leak 1 to `repaired` with `repaired_on` 2027-03-05, adds a held initial test linked to leak 1, and changes leak 2 to `not_repaired` with reason "Needs shutdown of the freezer; scheduled for the outage"
- **Then** the exceedance detail lists both leaks, leak 1 with its test, leak 2 with its reason, each status change has its history row and `status_reason`, and `records.packentry.added` and the status events were written in the same transactions

### REF-42-AC2: required fields by status (negative)
- **Given** the same record
- **When** Marcus sets a leak to `repaired` without `repaired_on`, a leak to `not_repaired` without a reason, and adds a leak without a location
- **Then** each is 422 naming the field, no entry or status row changes

### REF-42-AC3: a locked record still takes leak entries
- **Given** the exceedance record locked by a signature (after an R5 plan is signed)
- **When** Marcus adds a leak and changes a leak status
- **Then** both succeed because the kind is `post_lock`, while a change to a header field is 409 `record_locked` and needs an addendum

### REF-42-AC4: concurrency on one leak
- **Given** two technicians changing the same leak's status at the same moment
- **When** both send the change with the same row version
- **Then** one wins, the other gets 409 (row version), and the history shows one transition

### REF-42-AC5: failure code and component never touch a clock
- **Given** a leak with component `valve` and a failure code
- **When** the entry is saved and later changed
- **Then** no clock, due date or outcome changes, and the same fields are available to the failure reports (WOM-20) unchanged

### REF-42-AC6: permission, actor and isolation with negative control
- **Given** a user without `refrigerant.create`, an import batch and an API key, Ravi Shah with rights only at Depot South, and Nadia Cole of Bravo
- **When** each adds a leak entry to Alpha's Harbor record
- **Then** the user gets 403, import and API key are refused with `regulated_action_person_only` (entries are human only), Ravi and Nadia get 404 with the same body; negative control NC1: Marcus adds, 200; NC2: Marcus reads the list, 200

### REF-42-AC7: replay
- **Given** the add-leak request sent twice with the same operation id
- **When** both arrive
- **Then** one entry exists (the second returns the stored one), seq numbers have no gap

## Deferred

The appliance packet that prints the leak list is REF-66 (R6). Performer certification stamps on identification are filled by R6 (REF-60); R4 declares the fields.
