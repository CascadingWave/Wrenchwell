---
id: HCF-46
title: "Life-safety concern request category sets the safety flag"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Should
phase: run13b
slice: "F6"
round: "R3"
status: Resolved
source: "F6 row HCF-46; G4 HCF-46; Addendum HR21"
tag: PARTIAL
decisions: ["HR21","HR9","D5","WRQ-02","WOM-08"]
owner-overlap: "WRQ-02 (anonymous link rules), WOM-08, WOM-33, request categories F33"
screens: ["Request form (category picker)","Public intake form","Reviewer alert"]
components: ["request_category columns","request_categories manifest key","RequestNotices.SafetyFlaggedAsync"]
---

# HCF-46 - Life-safety concern request category sets the safety flag

## Requirement

A request category "life-safety concern" (for example a blocked sprinkler head or a latched-open fire door) sets the safety flag, raises priority per licensee rules and notifies the named roles. The request still goes through approval and planning; no auto-assignment (D5). Anonymous link requests keep WRQ-02 rules (name and verified contact). Priority Should.

## Grounding

Tag: PARTIAL. Basis main 09ddf9dd, paths relative to `backend/src/<Project>`.

- `SafetyFlag` comes from the requester's answer: `Work/RequestService.cs:493`, `Work/PublicIntakeService.cs:378` (link path sets `Status = safety ? New : AwaitingConfirmation`).
- Alerts: `Work/RequestNotices.cs:284` (designated reviewers, fallback, triage holders); escalation `Work/RequestSafetyEscalation.cs:19`.
- Categories are tenant data with versioned forms (`Data/HandWritten/RequestCategories.cs`, `Work/RequestCategoryService.cs`); no column sets the flag; no manifest key provisions categories (not found by `request_categories`). Whether a rule can set a request priority is NOT verified (the `settable_fields` seed is `["priority"]`, `Data/Seed/system-seed.json:618`).

## Design

Code (M290): `request_category.sets_safety_flag` (default false), `urgency_floor` (nullable), `pack_item_code` (unique per org). Both intake paths OR the category flag into `SafetyFlag` and raise `SuggestedUrgency` to at least `urgency_floor`, never lower. On the link path the request stays `AwaitingConfirmation` until the contact is verified (WRQ-02); the alert fires at confirmation (O3). Extra recipients: roles named in pack setting `hcf.life_safety_request.notify_roles` (HR9, no SMS). New manifest key `request_categories` provisions `hcf.life_safety_concern` at switch-on, idempotent by `pack_item_code`. Admin edits of the two columns are audited before and after. Foreign category id 404. No auto-assignment.

## Acceptance

### HCF-46-AC1: signed-in nurse reports a blocked sprinkler head
- **Given** category "Life-safety concern" with `sets_safety_flag` true and `urgency_floor` high, and nurse Lena Brooks who leaves the safety box unticked
- **When** she submits a request at North Campus
- **Then** the request has the safety flag, urgency high, the designated reviewers and the named role receive the alert, and the status is New awaiting triage with no assignee

### HCF-46-AC2: anonymous link keeps WRQ-02 (negative)
- **Given** a public intake link and the same category
- **When** a visitor submits without a verified contact
- **Then** the request stays awaiting confirmation, no reviewer alert fires yet, and after confirmation the alert fires once

### HCF-46-AC3: other categories unchanged and urgency never lowered
- **Given** category "Leaking tap" (flag false) and a life-safety request where the requester chose urgency critical
- **When** both are submitted
- **Then** the tap request has no flag, and the critical urgency stays critical (floor only raises)

### HCF-46-AC4: cross-org and idempotent provisioning
- **Given** category C-901 of org B, and the pack switched off and on again after the licensee renamed the category
- **When** org A submits with C-901, and the switch-on runs
- **Then** C-901 is 404 like an unknown id, and no second category is created

## Deviations and open points

O3 (anonymous confirm hook) and the `urgency_floor` stand-in for the priority rule are open points in the round spec.

## Deferred

Automatic priority by a Module J rule on requests (not verified); auto-assignment (D5).

## Build notes (Run 13b R3)

Resolved in round R3 (commits 2b4c7dc8 red-first tests and the R3 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR3*Tests.cs, Tests.Structural/Run13bRoundR3Tests.cs and Tests.Unit/Healthcare/ValueCheckRulesTests.cs. Forks F1550 to F1558 in the run status file.
