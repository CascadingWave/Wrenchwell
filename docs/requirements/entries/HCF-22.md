---
id: HCF-22
title: "Response record: two values, person-only; the product never says a response is adequate"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Must
phase: run13b
slice: "F6"
round: "R2"
status: Resolved
source: "F6 file row HCF-22 (H-C); grounding G3 (HCF-22); Addendum HR10"
tag: REUSE
decisions: ["HR10", "HR27", "HR28", "D4", "Run 12 S-series person-only guard"]
owner-overlap: "HCF-23 (fire watch response starts the log), HCF-24 (closing over limit keeps the flag), HCF-25 (over-limit instants), HCF-47 and HCF-48 (R3: wording and AI tests), HCF-28 (board filter no response recorded)"
screens: ["healthcare/impairments/:id (response)", "healthcare/impairments/board"]
components: ["entry kind response (layout data)", "POST /healthcare/impairments/{id}/responses", "ImpairmentRecordRules hook (response_value, limit_passed_no_response)", "RegulatedActorGuard"]
---

# HCF-22 - Response record

## Requirement

**Response record.** When an impairment passes the limit, the record needs a response chosen from exactly two values taken from the source, "building or portion evacuated" or "fire watch established", with who decided, who carried it out, and the time. Until a response is recorded, the record shows "no response recorded" and stays escalated. The product records the choice; it never selects the response and never states that a response is adequate. If the system is restored before the limit, the response is "not required, restored within limit" and the restoration time is the evidence. Acceptance (F6): given an impairment over the limit with no response, when a user tries to close it as restored, then the close is allowed only with the restoration sign-off and the record keeps the flag "limit passed with no response recorded". Priority: Must (Pack-1). Source: 482.41(b)(8)(i), (ii); WOM-51.

## Grounding

Tag: REUSE, all data plus one hook.

- Field kinds `choice`, `user_ref`, `datetime` (`Packs.Contracts/PackManifestValidation.cs:20`); entry kinds with statuses and `ref_entry_id`; entry fields immutable, only status moves, actor human only (`M113_*.sql:79,100-112`; `Retention/PackRecordLinksEntries.cs:350-356`).
- Entry hooks (`PackRecordLinksEntries.cs:359-369`) and the final-sign hook `PrepareFinalSignAsync` (`Retention/RecordSigning.cs:340-352`); pattern for a record rules hook `Hosting/SafetyR3Registration.cs:23`.
- The two selectable values are data; the third value "not required, restored within limit" is DERIVED (code, from instants) and never selectable. "Never selects" = no default value.

## Design

- Entry kind `response`, statuses `recorded`, `superseded`; fields `choice` (`evacuated`, `fire_watch_established`; required, no default), `decided_by` (user_ref, required), `carried_out_by` (user_ref, required), `late_reason`; the entry's occurred-at is the time (future tolerance 5 minutes; beyond the late margin needs the reason).
- `POST /api/v1/healthcare/impairments/{id}/responses` (`healthcare.create`, operation id). A second response supersedes the first by `ref_entry_id` with a reason; entries are never edited.
- Hook `ImpairmentRecordRules` writes `response_value` (`evacuated`, `fire_watch_established`, or derived `not_required_restored_within_limit` when restored with `over_limit` false) and `limit_passed_no_response` (true when over limit and no response recorded; stays true after close).
- A response may be recorded at any time while the record is open or restored, including before the limit passes (a person's choice); the screen shows "no response recorded" in red only after the limit passed.
- Recording `fire_watch_established` starts the fire watch plan in the same request (HCF-23); `evacuated` and the restoration end it.
- Closing over limit with no response is allowed (D4: closing finished work is never blocked) with the restoration sign-off; the flag stays and the board filter "no response recorded" lists it.
- The product never states a response is adequate; texts say "response recorded", "no response recorded", "limit passed with no response recorded" only.
- Non-person actors are refused (audited `healthcare.impairment.action_refused`).

## SME lens notes

AI persona lenses, not experts. Life-safety lens: the product must not offer a recommended choice; both values carry equal weight and no default [SME]. Counsel lens: the product does not interpret the source's two options; it stores which one a person chose [SME]. No real practitioner has reviewed this.

## Acceptance

### HCF-22-AC1: over the limit with no response: close keeps the flag
- **Given** a record started 2027-06-15 08:00, restored 19:30 the same day (11 hours 30 minutes), no response recorded, Dana Ortiz as repairer and Ravi Menon holding `healthcare.sign`
- **When** Ravi signs the restoration slot and the record closes
- **Then** the close succeeds, `limit_passed_no_response` is true and stays true, `response_value` is empty, the board shows "limit passed with no response recorded", and no text says a response was adequate

### HCF-22-AC2: restored within the limit derives the third value
- **Given** a record started 08:00 and restored at 14:00 (6 hours) with no response entry
- **When** the restoration is signed
- **Then** `response_value` reads "not required, restored within limit" (derived), `limit_passed_no_response` is false, and a request that sets `response_value` or that sends `choice` "not_required" is refused 422

### HCF-22-AC3: exactly two values, with who and when
- **Given** an open record at 11 hours with no response
- **When** Dana posts a response with `choice` "evacuated" and no `decided_by`, then with `decided_by` Ravi Menon and `carried_out_by` Dana Ortiz at 18:20, then posts `choice` "partial"
- **Then** the first is refused 422 (who decided is required), the second is stored with status `recorded`, the third is refused 422 (not one of the two values), `healthcare.impairment.response_recorded` is audited, and the record stays flagged over limit until restoration

### HCF-22-AC4: correction supersedes, never edits (replay)
- **Given** a recorded response "evacuated"
- **When** Dana sends a corrected response "fire_watch_established" with reason "Wrong option selected", and the same call is replayed three times
- **Then** the first entry is `superseded` with its fields unchanged, one new entry is `recorded` (referencing the old), the replays add nothing, and one fire watch plan exists

### HCF-22-AC5: a rule or AI cannot record a response; a foreign organization cannot see it (negative)
- **Given** an automation rule, an AI caller and Nadia Cole of Bravo
- **When** each posts a response on the Alpha record
- **Then** rule and AI are refused (403 `regulated_action_person_only`, own-transaction audit), Nadia gets 404 (same body as an unknown id), nothing changes; control: Dana (Alpha) posts and gets 201

## Build notes (Run 13b R2)

Resolved in round R2 (commits 95521796 red-first tests, 8bdbb7ac code, and the R2 close commit with the QA-R2 defect fixes D1 to D7 and M260); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR2*Tests.cs, Tests.Structural/Run13bRoundR2Tests.cs and Tests.Unit ImpairmentElapsedMathTests. Forks F1525 to F1548 in the run status file.
